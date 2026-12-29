using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HardwareFailureTests
{
    [Fact]
    public async Task InitializationFailureLeavesTouchModulesUsableUntilProviderRecovers()
    {
        var provider = new FaultingProvider { FailInitialization = true };
        var directory = Directory.CreateTempSubdirectory();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await using var app = CreateApplication(provider, directory.FullName);
            await app.StartAsync(timeout.Token);
            using var client = CreateClient(app);

            Assert.True(provider.IsAvailable); // Initialization failed after opening hardware.
            Assert.False(await ReadAvailabilityAsync(client, "/api/settings", timeout.Token));
            Assert.False(await ReadAvailabilityAsync(client, "/api/dashboard/state", timeout.Token));
            await VerifyTouchActionsAsync(client, timeout.Token);
            Assert.Equal(0, provider.ReadsStarted);

            provider.FailInitialization = false;
            var state = app.Services.GetRequiredService<DashboardState>();
            await WaitForAsync(() => provider.ReadsStarted == 1 && state.GetSnapshot().IsHardwareAvailable, timeout.Token);
            Assert.True(await ReadAvailabilityAsync(client, "/api/settings", timeout.Token));
            Assert.True(await ReadAvailabilityAsync(client, "/api/dashboard/state", timeout.Token));

            provider.Publish(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed));
            await WaitForAsync(() => state.GetSnapshot().ActivePageId == "spotify", timeout.Token);
            var output = app.Services.GetRequiredService<LedOutput>();
            var runningLight = new LedCommand(LedId.Led3, new RgbColor(0, 96, 255));
            await WaitForAsync(() => output.GetSnapshot().Contains(runningLight), timeout.Token);
            Assert.Single(provider.AppliedWrites, write => write == runningLight);

            await app.StopAsync(timeout.Token);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Assert.Equal(1, provider.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamOrWriteFailureRecoversWithOneReaderAndWorkingTouchActions(bool failWrite)
    {
        var provider = new FaultingProvider();
        var directory = Directory.CreateTempSubdirectory();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            await using var app = CreateApplication(provider, directory.FullName);
            await app.StartAsync(token);
            using var client = CreateClient(app);
            var output = app.Services.GetRequiredService<LedOutput>();
            var state = app.Services.GetRequiredService<DashboardState>();
            await WaitForAsync(() => provider.ReadsStarted == 1 && state.GetSnapshot().IsHardwareAvailable, token);

            var command = new LedCommand(LedId.Led1, new RgbColor(10, 20, 30));
            provider.FailInitialization = true;
            if (failWrite)
            {
                provider.FailNextWrite = true;
                // Drive the failing write through the unrelated lighting worker.
                using var started = await client.PostAsync("/api/focus-timer/start", null, token);
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            }
            else
            {
                provider.FailRead();
            }

            await WaitForAsync(() => !state.GetSnapshot().IsHardwareAvailable, token);
            Assert.False(await ReadAvailabilityAsync(client, "/api/settings", token));
            Assert.False(await ReadAvailabilityAsync(client, "/api/dashboard/state", token));
            Assert.Equal(LedWriteResult.Unavailable, await output.SetAsync(command, token));
            Assert.All(output.GetSnapshot(), led => Assert.Equal(RgbColor.Off, led.Color));
            await VerifyTouchActionsAsync(client, token);

            // Observe a failed retry before allowing the next initialization to succeed.
            await WaitForAsync(() => provider.Initializations >= 2, token);
            provider.FailInitialization = false;
            await WaitForAsync(() => provider.ReadsStarted == 2 && state.GetSnapshot().IsHardwareAvailable, token);
            Assert.True(await ReadAvailabilityAsync(client, "/api/settings", token));
            Assert.True(await ReadAvailabilityAsync(client, "/api/dashboard/state", token));

            var dispatcher = app.Services.GetRequiredService<HardwareEventDispatcher>();
            var input = new ButtonEvent(ButtonId.Button2, InputEdge.Pressed);
            Assert.Equal("home", state.GetSnapshot().ActivePageId);
            provider.Publish(input);
            await WaitForAsync(() => state.GetSnapshot().ActivePageId == "spotify", token);
            Assert.Single(dispatcher.GetRecentEvents(), item => ReferenceEquals(item, input));

            Assert.Equal(LedWriteResult.Applied, await output.SetAsync(command, token));
            Assert.Equal(command, Assert.Single(provider.AppliedWrites, write => write.Led == command.Led));
            // The focus session started during the outage is applied by the still-running worker.
            var runningLight = new LedCommand(LedId.Led3, new RgbColor(0, 96, 255));
            await WaitForAsync(() => output.GetSnapshot().Contains(runningLight), token);
            Assert.Single(provider.AppliedWrites, write => write == runningLight);
            Assert.Equal(2, provider.ReadsStarted);
            Assert.Equal(1, provider.ActiveReaders);

            await app.StopAsync(token);
            Assert.Equal(0, provider.ActiveReaders);
            Assert.Equal(failWrite ? 2 : 1, provider.CancelledReads);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Assert.Equal(1, provider.Disposals);
    }

    [Fact]
    public async Task ShutdownCancelsAnActiveRetryBeforeDisposingTheProvider()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var provider = new FaultingProvider { FailInitialization = true, BlockRetry = true };
        var builder = Host.CreateApplicationBuilder();
        var navigation = new DashboardNavigation();
        builder.Services.AddSignalR();
        builder.Services.AddSingleton(new DashboardState(navigation,
            new HardwareEventDispatcher(0, new GlobalNavigationControls(navigation))));
        builder.Services.AddSingleton<DashboardUpdates>();
        builder.Services.AddSingleton<IHardwareProvider>(provider);
        builder.Services.AddHostedService<HardwareEventConsumer>();
        var host = builder.Build();
        await using (var disposal = (IAsyncDisposable)host)
        {
            await host.StartAsync(timeout.Token);
            await provider.RetryStarted.Task.WaitAsync(timeout.Token);
            await host.StopAsync(timeout.Token);
            Assert.True(provider.RetryCancelled);
            Assert.Equal(2, provider.Initializations);
            Assert.Equal(0, provider.ReadsStarted);
            Assert.Equal(1, provider.Disposals);
        }

        Assert.Equal(1, provider.Disposals);
    }

    private static WebApplication CreateApplication(FaultingProvider provider, string dataDirectory) =>
        Program.BuildApplication(["--environment", "Development", "--Hardware:Provider", "Unavailable",
            "--urls", "http://127.0.0.1:0", "--Tasks:DataDirectory", dataDirectory], provider);

    private static HttpClient CreateClient(WebApplication app) =>
        new(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(Assert.Single(app.Urls)) };

    private static async Task VerifyTouchActionsAsync(HttpClient client, CancellationToken token)
    {
        using var health = await client.GetAsync("/api/health", token);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var summary = await health.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal("healthy", summary.GetProperty("status").GetString());

        using var page = await client.PutAsJsonAsync("/api/navigation", new { pageId = "home" }, token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        using var playback = await client.PostAsync("/api/playback/play", null, token);
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
        using var reset = await client.PostAsync("/api/focus-timer/reset", null, token);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using var timer = await client.PostAsync("/api/focus-timer/start", null, token);
        Assert.Equal(HttpStatusCode.OK, timer.StatusCode);
        using var task = await client.PostAsJsonAsync("/api/tasks", new { title = "Available during outage" }, token);
        Assert.Equal(HttpStatusCode.Created, task.StatusCode);
        var tasks = await client.GetFromJsonAsync<JsonElement>("/api/tasks", token);
        Assert.Equal("Available during outage", Assert.Single(tasks.EnumerateArray()).GetProperty("title").GetString());
    }

    private static async Task<bool> ReadAvailabilityAsync(HttpClient client, string path, CancellationToken token)
    {
        var snapshot = await client.GetFromJsonAsync<JsonElement>(path, token);
        return snapshot.GetProperty("isHardwareAvailable").GetBoolean();
    }

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken token)
    {
        while (!condition())
            await Task.Delay(10, token);
    }

    private sealed class FaultingProvider : IHardwareProvider
    {
        private readonly Channel<Func<HardwareEvent>> events = Channel.CreateUnbounded<Func<HardwareEvent>>();
        private int initializations;
        private int readsStarted;
        private int activeReaders;
        private int cancelledReads;
        private int disposals;
        private volatile bool isAvailable;

        public bool IsAvailable => isAvailable;
        public volatile bool FailInitialization;
        public volatile bool FailNextWrite;
        public bool BlockRetry { get; init; }
        public bool RetryCancelled { get; private set; }
        public int Initializations => Volatile.Read(ref initializations);
        public int ReadsStarted => Volatile.Read(ref readsStarted);
        public int ActiveReaders => Volatile.Read(ref activeReaders);
        public int CancelledReads => Volatile.Read(ref cancelledReads);
        public int Disposals => Volatile.Read(ref disposals);
        public TaskCompletionSource RetryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<LedCommand> AppliedWrites { get; } = new();

        public async ValueTask InitializeAsync(CancellationToken cancellationToken)
        {
            Assert.Equal(0, ActiveReaders);
            var fail = FailInitialization;
            var attempt = Interlocked.Increment(ref initializations);
            if (BlockRetry && attempt == 2)
            {
                RetryStarted.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                finally
                {
                    RetryCancelled = cancellationToken.IsCancellationRequested;
                }
            }

            isAvailable = true;
            if (fail)
                throw new IOException("Fake initialization failure");
        }

        public async IAsyncEnumerable<HardwareEvent> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref readsStarted);
            Interlocked.Increment(ref activeReaders);
            try
            {
                await foreach (var getEvent in events.Reader.ReadAllAsync(cancellationToken))
                    yield return getEvent();
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                    Interlocked.Increment(ref cancelledReads);
                Interlocked.Decrement(ref activeReaders);
            }
        }

        public void Publish(HardwareEvent input) => Assert.True(events.Writer.TryWrite(() => input));

        public void FailRead() =>
            Assert.True(events.Writer.TryWrite(() => throw new IOException("Fake read failure")));

        public ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailNextWrite)
            {
                FailNextWrite = false;
                throw new IOException("Fake write failure");
            }

            AppliedWrites.Enqueue(command);
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref disposals);
            Assert.Equal(0, ActiveReaders);
            isAvailable = false;
            return ValueTask.CompletedTask;
        }
    }
}
