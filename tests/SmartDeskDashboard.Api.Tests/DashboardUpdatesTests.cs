using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class DashboardUpdatesTests
{
    private const string DashboardHubPath = "/api/dashboard/updates";
    private const string DiagnosticsHubPath = "/api/diagnostics/hardware-events";
    private const string LedHubPath = "/api/simulator/leds/updates";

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
    public void StateRevisionsTrackChangesToPageAndAvailability()
    {
        var navigation = new DashboardNavigation();
        var state = new DashboardState(navigation,
            new HardwareEventDispatcher(0, new GlobalNavigationControls(navigation)));

        Assert.Equal(new DashboardSnapshot("home", false, 0), state.GetSnapshot());
        Assert.Null(state.SelectPage("unknown").Navigation);
        Assert.Null(state.SelectPage("home").Update);
        Assert.Equal(new DashboardSnapshot("spotify", false, 1), state.SelectPage("spotify").Update);
        Assert.Equal((new DashboardSnapshot("spotify", true, 2), true), state.Dispatch(new HardwareAvailabilityChanged(true)));
        Assert.Equal((new DashboardSnapshot("home", true, 3), true), state.Dispatch(new ButtonEvent(ButtonId.Button1, InputEdge.Pressed)));
        Assert.Equal((new DashboardSnapshot("home", true, 3), false), state.Dispatch(new ButtonEvent(ButtonId.Button1, InputEdge.Released)));
        Assert.Equal((new DashboardSnapshot("home", true, 3), false), state.Dispatch(new HardwareAvailabilityChanged(true)));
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
        Assert.True(simulator.TryPublishInput(new ButtonEvent(ButtonId.Button3, InputEdge.Pressed)));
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
            var snapshot = await connection.ReadUpdateAsync("LedOutput", token);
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
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(Assert.Single(app.Urls));
        using var negotiation = await client.PostAsync(DiagnosticsHubPath + "/negotiate?negotiateVersion=1", null, token);
        Assert.Equal(HttpStatusCode.NotFound, negotiation.StatusCode);
        using var diagnosticSocket = new SignalRConnection();
        await Assert.ThrowsAsync<WebSocketException>(() => diagnosticSocket.ConnectAsync(client.BaseAddress!, DiagnosticsHubPath, token));

        using var dashboard = new SignalRConnection();
        await dashboard.ConnectAsync(client.BaseAddress!, DashboardHubPath, token);
        var snapshot = await dashboard.ReadUpdateAsync("DashboardState", token);
        Assert.Equal("home", snapshot.GetProperty("activePageId").GetString());
        Assert.False(snapshot.GetProperty("isHardwareAvailable").GetBoolean());
    }

    private static HttpClient CreateClient(string address) =>
        new(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(address) };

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
