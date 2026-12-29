using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class DashboardUpdatesTests
{
    private const string DashboardHubPath = "/api/dashboard/updates";
    private const string DiagnosticsHubPath = "/api/diagnostics/hardware-events";
    private const string LedHubPath = "/api/simulator/leds/updates";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaturatedSimulatorDispatchesAcceptedInputsOnceAndReconnectsWithBoundedHistory(bool encoder)
    {
        const int capacity = 128;
        const int historyCapacity = 5;
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--Hardware:EventHistoryCapacity",
                historyCapacity.ToString(), "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var releaseDispatch = new ManualResetEventSlim();
        var dispatchPaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatched = Channel.CreateUnbounded<(HardwareEvent Input, int? Volume)>();
        var marker = new ButtonEvent(ButtonId.Button1, InputEdge.Released);
        var playback = Assert.IsType<MockPlayback>(app.Services.GetRequiredService<IPlaybackProvider>());
        var dispatcher = app.Services.GetRequiredService<HardwareEventDispatcher>();
        dispatcher.EventDispatched += input =>
        {
            if (input == marker)
            {
                dispatchPaused.TrySetResult();
                releaseDispatch.Wait(token);
            }

            dispatched.Writer.TryWrite((input, playback.GetSnapshot().Volume));
        };

        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        using var selection = await client.PutAsJsonAsync("/api/navigation", new { pageId = "spotify" }, token);
        Assert.Equal(HttpStatusCode.OK, selection.StatusCode);

        using (var diagnostics = new SignalRConnection())
        {
            await diagnostics.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);
            await diagnostics.ReadUpdateAsync("HardwareHistory", token);
        }

        Assert.Equal(new HardwareAvailabilityChanged(true), (await dispatched.Reader.ReadAsync(token)).Input);
        var expected = new List<HardwareEvent>();
        try
        {
            using var start = await client.PostAsJsonAsync("/api/simulator/buttons",
                new { button = 1, edge = "Released" }, token);
            Assert.Equal(HttpStatusCode.NoContent, start.StatusCode);
            await dispatchPaused.Task.WaitAsync(token);

            for (var index = 0; index < capacity; index++)
            {
                var direction = index % 2 == 0 ? EncoderDirection.Clockwise : EncoderDirection.CounterClockwise;
                var button = index % 4 < 2 ? ButtonId.Button4 : ButtonId.Button5;
                var edge = index % 2 == 0 ? InputEdge.Pressed : InputEdge.Released;
                using var response = encoder
                    ? await client.PostAsJsonAsync("/api/simulator/encoder", new { action = direction.ToString() }, token)
                    : await client.PostAsJsonAsync("/api/simulator/buttons",
                        new { button = (int)button, edge = edge.ToString() }, token);
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                expected.Add(encoder ? new EncoderRotationEvent(direction) : new ButtonEvent(button, edge));
            }

            using var rejection = encoder
                ? await client.PostAsJsonAsync("/api/simulator/encoder", new { action = "Clockwise" }, token)
                : await client.PostAsJsonAsync("/api/simulator/buttons", new { button = 1, edge = "Pressed" }, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, rejection.StatusCode);
            Assert.Equal("application/problem+json", rejection.Content.Headers.ContentType?.MediaType);
            var problem = await rejection.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal("Simulator could not accept input", problem.GetProperty("title").GetString());

            // The disconnect still fits after all shared slots have been claimed.
            using var disconnected = await client.PutAsJsonAsync("/api/simulator/availability", new { isAvailable = false }, token);
            Assert.Equal(HttpStatusCode.NoContent, disconnected.StatusCode);
            using var premature = await client.PutAsJsonAsync("/api/simulator/availability", new { isAvailable = true }, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, premature.StatusCode);
        }
        finally
        {
            releaseDispatch.Set();
        }

        Assert.Equal(marker, (await dispatched.Reader.ReadAsync(token)).Input);
        foreach (var input in expected)
        {
            var applied = await dispatched.Reader.ReadAsync(token);
            Assert.Equal(input, applied.Input);
            if (input is EncoderRotationEvent rotation)
                Assert.Equal(rotation.Direction == EncoderDirection.Clockwise ? 55 : 50, applied.Volume);
        }

        Assert.Equal(new HardwareAvailabilityChanged(false), (await dispatched.Reader.ReadAsync(token)).Input);
        using var recovered = await client.PutAsJsonAsync("/api/simulator/availability", new { isAvailable = true }, token);
        Assert.Equal(HttpStatusCode.NoContent, recovered.StatusCode);
        Assert.Equal(new HardwareAvailabilityChanged(true), (await dispatched.Reader.ReadAsync(token)).Input);

        var state = app.Services.GetRequiredService<DashboardState>();
        var current = state.GetSnapshot();
        Assert.Equal("spotify", current.ActivePageId);
        Assert.True(current.IsHardwareAvailable);
        Assert.Equal(encoder ? capacity : capacity / 2, current.ControlRevision);
        var history = state.GetHardwareHistory();
        Assert.Equal(capacity + 4, history.Revision);
        Assert.Equal(expected.TakeLast(historyCapacity - 2).Concat(
            [new HardwareAvailabilityChanged(false), new HardwareAvailabilityChanged(true)]), history.Events);

        using var reconnected = new SignalRConnection();
        await reconnected.ConnectAsync(client.BaseAddress!, DashboardHubPath, token);
        var restored = await reconnected.ReadUpdateAsync("DashboardState", token,
            snapshot => snapshot.GetProperty("revision").GetInt64() >= current.Revision);
        Assert.Equal(current, restored.Deserialize<DashboardSnapshot>(JsonSerializerOptions.Web));
        using var diagnosticsReconnected = new SignalRConnection();
        await diagnosticsReconnected.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);
        var restoredHistory = await diagnosticsReconnected.ReadUpdateAsync("HardwareHistory", token,
            update => update.GetProperty("revision").GetInt64() >= history.Revision);
        Assert.Equal(history.Revision, restoredHistory.GetProperty("revision").GetInt64());
        Assert.Equal(historyCapacity, restoredHistory.GetProperty("events").GetArrayLength());
        Assert.Equal(current, state.GetSnapshot());
        Assert.Equal(50, playback.GetSnapshot().Volume);
        Assert.False(dispatched.Reader.TryRead(out _));
        await app.StopAsync(token);
    }

    [Fact]
    public async Task StalledBroadcastsAllowHardwareDispatchAndRestAndDeliverLatestSnapshotAfterRecovery()
    {
        var dashboardSend = new StalledHub<DashboardHub>();
        var ledSend = new StalledHub<SimulatorLedHub>();
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"],
            configureServices: services =>
            {
                services.AddSingleton<IHubContext<DashboardHub>>(dashboardSend);
                services.AddSingleton<IHubContext<SimulatorLedHub>>(ledSend);
            });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        using var diagnostics = new SignalRConnection();
        await diagnostics.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);

        var first = Assert.IsType<DashboardSnapshot>(await dashboardSend.Started.Reader.ReadAsync(token));
        Assert.Equal("home", first.ActivePageId);
        Assert.True(first.IsHardwareAvailable);

        var simulator = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());
        Assert.True(simulator.TryPublishInput(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed)));
        await diagnostics.ReadUpdateAsync("HardwareEvent", token,
            update => update.GetProperty("dashboard").GetProperty("activePageId").GetString() == "spotify");

        using var selection = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
        Assert.Equal(HttpStatusCode.OK, selection.StatusCode);
        using var timer = await client.PostAsync("/api/focus-timer/start", null, token);
        Assert.Equal(HttpStatusCode.OK, timer.StatusCode);
        var initialLeds = Assert.IsType<LedOutputSnapshot>(await ledSend.Started.Reader.ReadAsync(token));
        Assert.Equal(new RgbColor(0, 96, 255), initialLeds.Leds[2].Color);
        using var overrideLed = await client.PutAsJsonAsync("/api/simulator/leds/1", new { red = 50, green = 0, blue = 0 }, token);
        Assert.Equal(HttpStatusCode.NoContent, overrideLed.StatusCode);
        Assert.True(simulator.TryPublishInput(new EncoderButtonEvent(InputEdge.Pressed)));
        await diagnostics.ReadUpdateAsync("HardwareEvent", token,
            update => update.GetProperty("hardwareEvent").GetProperty("kind").GetString() == "encoderButton");

        var state = app.Services.GetRequiredService<DashboardState>().GetSnapshot();
        Assert.Equal("productivity", state.ActivePageId);
        Assert.Equal(1, state.ControlRevision);
        Assert.False(dashboardSend.Started.Reader.TryRead(out _));
        Assert.False(ledSend.Started.Reader.TryRead(out _));

        dashboardSend.Release.TrySetResult();
        ledSend.Release.TrySetResult();
        Assert.Equal(state, await dashboardSend.Started.Reader.ReadAsync(token));
        var output = Assert.IsType<LedOutputSnapshot>(await ledSend.Started.Reader.ReadAsync(token));
        Assert.Equal(new RgbColor(50, 0, 0), output.Leds[0].Color);
        await app.StopAsync(token);
    }

    [Fact]
    public async Task HardwareHistoryStreamsBoundedSnapshotsAndResynchronisesOnReconnect()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--Hardware:EventHistoryCapacity", "2",
                "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        var simulator = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());

        using (var diagnostics = new SignalRConnection())
        {
            await diagnostics.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);
            await AssertHistory(diagnostics, 1, "availability");
            Assert.True(simulator.TryPublishEncoderClick());
            await AssertHistory(diagnostics, 3, "encoderButton", "encoderButton");
            Assert.True(simulator.TrySetAvailability(false));
            await AssertHistory(diagnostics, 4, "encoderButton", "availability");
        }

        Assert.True(simulator.TrySetAvailability(true));
        using var reconnected = new SignalRConnection();
        await reconnected.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);
        var events = await AssertHistory(reconnected, 5, "availability", "availability");
        Assert.False(events[0].GetProperty("isAvailable").GetBoolean());
        Assert.True(events[1].GetProperty("isAvailable").GetBoolean());

        async Task<JsonElement[]> AssertHistory(SignalRConnection socket, long revision, params string[] kinds)
        {
            var update = await socket.ReadUpdateAsync("HardwareHistory", token,
                snapshot => snapshot.GetProperty("revision").GetInt64() >= revision);
            Assert.Equal(revision, update.GetProperty("revision").GetInt64());
            var events = update.GetProperty("events").EnumerateArray().ToArray();
            Assert.Equal(kinds, events.Select(entry => entry.GetProperty("kind").GetString()));
            return events;
        }
    }

    [Fact]
    public async Task StateRevisionsTrackChangesToPageAndAvailability()
    {
        var navigation = new DashboardNavigation();
        var state = new DashboardState(navigation,
            new HardwareEventDispatcher(0, new GlobalNavigationControls(navigation)));

        Assert.Equal(new DashboardSnapshot("home", false, 0), state.GetSnapshot());
        Assert.Null(state.SelectPage("unknown").Navigation);
        Assert.Null(state.SelectPage("home").Update);
        Assert.Equal(new DashboardSnapshot("spotify", false, 1), state.SelectPage("spotify").Update);
        Assert.Equal((new DashboardSnapshot("spotify", true, 2), true), await state.DispatchAsync(new HardwareAvailabilityChanged(true)));
        Assert.Equal((new DashboardSnapshot("home", true, 3), true), await state.DispatchAsync(new ButtonEvent(ButtonId.Button1, InputEdge.Pressed)));
        Assert.Equal((new DashboardSnapshot("home", true, 3), false), await state.DispatchAsync(new ButtonEvent(ButtonId.Button1, InputEdge.Released)));
        Assert.Equal((new DashboardSnapshot("home", true, 3), false), await state.DispatchAsync(new HardwareAvailabilityChanged(true)));
        Assert.Equal(new DashboardSnapshot("home", true, 3), state.GetSnapshot());
    }

    [Fact]
    public async Task ConnectedClientsReceiveSimulatedNavigationAndAvailabilityUpdates()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        using var dashboard = new SignalRConnection();
        using var diagnostics = new SignalRConnection();
        await dashboard.ConnectAsync(client.BaseAddress!, DashboardHubPath, token);
        await diagnostics.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);

        var initial = await dashboard.ReadUpdateAsync("DashboardState", token,
            snapshot => snapshot.GetProperty("isHardwareAvailable").GetBoolean());
        Assert.Equal("home", initial.GetProperty("activePageId").GetString());
        await diagnostics.ReadUpdateAsync("DashboardState", token);

        using var selection = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
        Assert.Equal(HttpStatusCode.OK, selection.StatusCode);
        var touchUpdate = await dashboard.ReadUpdateAsync("DashboardState", token,
            snapshot => snapshot.GetProperty("revision").GetInt64() > initial.GetProperty("revision").GetInt64());
        Assert.Equal("productivity", touchUpdate.GetProperty("activePageId").GetString());

        var simulator = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());
        Assert.True(simulator.TryPublishInput(new EncoderRotationEvent(EncoderDirection.Clockwise)));
        var controlUpdate = await dashboard.ReadUpdateAsync("DashboardState", token);
        Assert.Equal("productivity", controlUpdate.GetProperty("activePageId").GetString());
        Assert.Equal(touchUpdate.GetProperty("revision").GetInt64() + 1, controlUpdate.GetProperty("revision").GetInt64());
        Assert.Equal(1, controlUpdate.GetProperty("controlRevision").GetInt64());
        await diagnostics.ReadUpdateAsync("HardwareEvent", token,
            update => update.GetProperty("hardwareEvent").GetProperty("kind").GetString() == "encoderRotation");

        Assert.True(simulator.TryPublishInput(new ButtonEvent(ButtonId.Button1, InputEdge.Pressed)));
        var pageUpdate = await dashboard.ReadUpdateAsync("DashboardState", token);
        Assert.Equal("home", pageUpdate.GetProperty("activePageId").GetString());
        Assert.Equal(controlUpdate.GetProperty("revision").GetInt64() + 1, pageUpdate.GetProperty("revision").GetInt64());

        var diagnostic = await diagnostics.ReadUpdateAsync("HardwareEvent", token);
        var button = diagnostic.GetProperty("hardwareEvent");
        Assert.Equal("button", button.GetProperty("kind").GetString());
        Assert.Equal(1, button.GetProperty("button").GetInt32());
        Assert.Equal("Pressed", button.GetProperty("edge").GetString());
        Assert.True(JsonElement.DeepEquals(pageUpdate, diagnostic.GetProperty("dashboard")));

        await simulator.DisposeAsync();
        var unavailable = await dashboard.ReadUpdateAsync("DashboardState", token);
        Assert.False(unavailable.GetProperty("isHardwareAvailable").GetBoolean());
        Assert.Equal(pageUpdate.GetProperty("revision").GetInt64() + 1, unavailable.GetProperty("revision").GetInt64());
        var disconnect = await diagnostics.ReadUpdateAsync("HardwareEvent", token);
        Assert.Equal("availability", disconnect.GetProperty("hardwareEvent").GetProperty("kind").GetString());
        Assert.False(disconnect.GetProperty("hardwareEvent").GetProperty("isAvailable").GetBoolean());
        Assert.True(JsonElement.DeepEquals(unavailable, disconnect.GetProperty("dashboard")));

        using var response = await client.GetAsync("/api/dashboard/state", token);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True(JsonElement.DeepEquals(unavailable, await response.Content.ReadFromJsonAsync<JsonElement>(token)));
    }

    [Fact]
    public async Task ReconnectingClientReceivesChangesMadeWhileItWasDisconnected()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        using var diagnostics = new SignalRConnection();
        await diagnostics.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token);

        using (var disconnected = new SignalRConnection())
        {
            await disconnected.ConnectAsync(client.BaseAddress!, DashboardHubPath, token);
            await disconnected.ReadUpdateAsync("DashboardState", token,
                snapshot => snapshot.GetProperty("isHardwareAvailable").GetBoolean());
        }

        var simulator = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());
        Assert.True(simulator.TryPublishInput(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed)));
        await simulator.DisposeAsync();
        await diagnostics.ReadUpdateAsync("HardwareEvent", token, update =>
        {
            var dashboard = update.GetProperty("dashboard");
            return dashboard.GetProperty("activePageId").GetString() == "spotify"
                && !dashboard.GetProperty("isHardwareAvailable").GetBoolean();
        });

        using var reconnected = new SignalRConnection();
        await reconnected.ConnectAsync(client.BaseAddress!, DashboardHubPath, token);
        var restored = await reconnected.ReadUpdateAsync("DashboardState", token);
        Assert.Equal("spotify", restored.GetProperty("activePageId").GetString());
        Assert.False(restored.GetProperty("isHardwareAvailable").GetBoolean());
    }

    [Fact]
    public async Task SimulatorLedHubStreamsApplicationOutputAndRestoresCurrentStateOnReconnect()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        var output = app.Services.GetRequiredService<LedOutput>();
        LedCommand[] expected = [
            new(LedId.Led1, RgbColor.Off), new(LedId.Led2, RgbColor.Off), new(LedId.Led3, RgbColor.Off)
        ];
        RgbColor[] colors = [new(255, 64, 0), new(8, 200, 4), new(20, 40, 255)];
        long revision = 0;

        using (var connected = new SignalRConnection())
        {
            await connected.ConnectAsync(client.BaseAddress!, LedHubPath, token);
            await AssertSnapshot(connected);

            for (var index = 0; index < colors.Length; index++)
            {
                await Apply(index, colors[index]);
                await AssertSnapshot(connected);
            }

            for (var index = 0; index < colors.Length; index++)
            {
                await Apply(index, RgbColor.Off);
                await AssertSnapshot(connected);
            }

            await ApplyTimerAction("start", new RgbColor(0, 96, 255));
            await ApplyTimerAction("reset", RgbColor.Off);

            async Task ApplyTimerAction(string action, RgbColor color)
            {
                using var response = await client.PostAsync("/api/focus-timer/" + action, null, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                expected[2] = new LedCommand(LedId.Led3, color);
                revision++;
                await AssertSnapshot(connected);
            }
        }

        await Apply(0, colors[2]);
        await Apply(2, colors[0]);
        using var reconnected = new SignalRConnection();
        await reconnected.ConnectAsync(client.BaseAddress!, LedHubPath, token);
        await AssertSnapshot(reconnected);

        async Task Apply(int index, RgbColor color)
        {
            expected[index] = expected[index] with { Color = color };
            Assert.Equal(LedWriteResult.Applied, await output.SetAsync(expected[index], token));
            revision++;
        }

        async Task AssertSnapshot(SignalRConnection connection)
        {
            var snapshot = await connection.ReadUpdateAsync("LedOutput", token,
                update => update.GetProperty("revision").GetInt64() >= revision);
            Assert.Equal(revision, snapshot.GetProperty("revision").GetInt64());
            Assert.Equal(expected, snapshot.GetProperty("leds").Deserialize<LedCommand[]>(JsonSerializerOptions.Web));
        }
    }

    [Theory]
    [InlineData("Production", "Simulated")]
    [InlineData("Development", "Unavailable")]
    public async Task HostWithoutSimulatorRejectsLedHubConnections(string environment, string provider)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--Hardware:Provider", provider, "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        using var negotiation = await client.PostAsync(LedHubPath + "/negotiate?negotiateVersion=1", null, token);
        Assert.Equal(HttpStatusCode.NotFound, negotiation.StatusCode);
        using var socket = new SignalRConnection();
        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(client.BaseAddress!, LedHubPath, token));
    }

    [Fact]
    public async Task ProductionExposesDashboardUpdatesAndRejectsDiagnosticConnections()
    {
        var webRoot = Directory.CreateTempSubdirectory("smart-desk-frontend-");
        try
        {
            const string index = """<!doctype html><html><script src="/assets/synthetic.js"></script></html>""";
            const string script = "console.log('Synthetic dashboard');";
            Directory.CreateDirectory(Path.Combine(webRoot.FullName, "assets"));
            Directory.CreateDirectory(Path.Combine(webRoot.FullName, "api"));
            File.WriteAllText(Path.Combine(webRoot.FullName, "index.html"), index);
            File.WriteAllText(Path.Combine(webRoot.FullName, "assets", "synthetic.js"), script);
            File.WriteAllText(Path.Combine(webRoot.FullName, "api", "synthetic.js"), script);

            await using var app = Program.BuildApplication(
                ["--environment", "Production", "--webroot", webRoot.FullName,
                    "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            await app.StartAsync(token);
            using var client = CreateClient(Assert.Single(app.Urls));

            foreach (var path in new[] { "/", "/dashboard/verification-route" })
            {
                using var page = await client.GetAsync(path, token);
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
                Assert.Equal(index, await page.Content.ReadAsStringAsync(token));
            }
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/dashboard/verification-route");
            using var head = await client.SendAsync(headRequest, token);
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Equal("text/html", head.Content.Headers.ContentType?.MediaType);
            Assert.Empty(await head.Content.ReadAsStringAsync(token));
            Assert.Equal(script, await client.GetStringAsync("/assets/synthetic.js", token));
            using var missingAsset = await client.GetAsync("/assets/missing.js", token);
            Assert.Equal(HttpStatusCode.NotFound, missingAsset.StatusCode);
            using var unknownApi = await client.GetAsync("/api/unknown", token);
            using var apiFile = await client.GetAsync("/api/synthetic.js", token);
            using var injection = await client.PostAsJsonAsync("/api/simulator/buttons", new { button = 1, edge = "Pressed" }, token);
            using var negotiation = await client.PostAsync(DiagnosticsHubPath + "/negotiate?negotiateVersion=1", null, token);
            foreach (var error in new[] { unknownApi, apiFile, injection, negotiation })
            {
                Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
                Assert.Equal("application/problem+json", error.Content.Headers.ContentType?.MediaType);
            }

            using var diagnosticSocket = new SignalRConnection();
            await Assert.ThrowsAsync<WebSocketException>(() => diagnosticSocket.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token));

            using var dashboard = new SignalRConnection();
            await dashboard.ConnectAsync(client.BaseAddress!, DashboardHubPath, token);
            var snapshot = await dashboard.ReadUpdateAsync("DashboardState", token);
            Assert.Equal("home", snapshot.GetProperty("activePageId").GetString());
            Assert.False(snapshot.GetProperty("isHardwareAvailable").GetBoolean());
            using var selection = await client.PutAsJsonAsync("/api/navigation", new { pageId = "device-settings" }, token);
            Assert.Equal(HttpStatusCode.OK, selection.StatusCode);
            var update = await dashboard.ReadUpdateAsync("DashboardState", token);
            Assert.Equal("device-settings", update.GetProperty("activePageId").GetString());
        }
        finally
        {
            webRoot.Delete(recursive: true);
        }
    }

    private static HttpClient CreateClient(string address) =>
        new(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(address) };

    private sealed class StalledHub<THub> : IHubContext<THub>, IHubClients, IClientProxy where THub : Hub
    {
        public Channel<object?> Started { get; } = Channel.CreateUnbounded<object?>();
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        IHubClients IHubContext<THub>.Clients => this;
        public IClientProxy All => this;

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken)
        {
            Started.Writer.TryWrite(Assert.Single(args));
            return Release.Task.WaitAsync(cancellationToken);
        }

        IGroupManager IHubContext<THub>.Groups => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => throw new NotSupportedException();
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    // Use the SignalR JSON handshake and invocation frames over WebSockets without a client package.
    private sealed class SignalRConnection : IDisposable
    {
        private const char RecordSeparator = '\u001e';
        private readonly ClientWebSocket socket = new();
        private readonly Queue<JsonElement> records = new();

        public async Task ConnectAsync(Uri address, string path, CancellationToken token)
        {
            socket.Options.Proxy = new WebProxy();
            var uri = new UriBuilder(address) { Scheme = "ws", Path = path }.Uri;
            await socket.ConnectAsync(uri, token);
            await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}" + RecordSeparator),
                WebSocketMessageType.Text, true, token);
            var handshake = await ReadRecordAsync(token);
            Assert.Empty(handshake.EnumerateObject());
        }

        public async Task<JsonElement> ReadUpdateAsync(string target, CancellationToken token,
            Func<JsonElement, bool>? matches = null)
        {
            while (true)
            {
                var record = await ReadRecordAsync(token);
                var type = record.GetProperty("type").GetInt32();
                if (type == 6) // SignalR keepalive
                    continue;

                Assert.Equal(1, type);
                var payload = Assert.Single(record.GetProperty("arguments").EnumerateArray());
                if (record.GetProperty("target").GetString() == target && (matches?.Invoke(payload) ?? true))
                    return payload;
            }
        }

        private async Task<JsonElement> ReadRecordAsync(CancellationToken token)
        {
            if (records.Count == 0)
            {
                var buffer = new byte[4096];
                using var message = new MemoryStream();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), token);
                    Assert.Equal(WebSocketMessageType.Text, result.MessageType);
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var payload = Encoding.UTF8.GetString(message.ToArray());
                Assert.EndsWith(RecordSeparator.ToString(), payload);
                foreach (var frame in payload.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    using var document = JsonDocument.Parse(frame);
                    records.Enqueue(document.RootElement.Clone());
                }
            }

            return records.Dequeue();
        }

        public void Dispose() => socket.Dispose();
    }
}
