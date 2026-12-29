using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using SmartDeskDashboard.Api.Hardware;

internal sealed class DashboardHub(DashboardState state) : Hub
{
    public override Task OnConnectedAsync() =>
        Clients.Caller.SendAsync("DashboardState", state.GetSnapshot(), Context.ConnectionAborted);
}

internal sealed class HardwareDiagnosticsHub(DashboardState state) : Hub
{
    internal const string HistoryMessage = "HardwareHistory";

    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("DashboardState", state.GetSnapshot(), Context.ConnectionAborted);
        await Clients.Caller.SendAsync(HistoryMessage, FormatHistory(state.GetHardwareHistory()), Context.ConnectionAborted);
    }

    internal static object FormatHistory(HardwareEventHistory history) =>
        new { history.Revision, events = history.Events.Select(FormatEvent).OfType<object>().ToArray() };

    internal static object? FormatEvent(HardwareEvent input) => input switch
    {
        ButtonEvent button => new { kind = "button", button = (int)button.Button, edge = button.Edge.ToString() },
        EncoderButtonEvent button => new { kind = "encoderButton", edge = button.Edge.ToString() },
        EncoderRotationEvent rotation => new { kind = "encoderRotation", direction = rotation.Direction.ToString() },
        HardwareAvailabilityChanged availability => new { kind = "availability", availability.IsAvailable },
        _ => null
    };
}

internal sealed class SimulatorLedHub(LedOutput output) : Hub
{
    internal const string SnapshotMessage = "LedOutput";

    public override Task OnConnectedAsync() =>
        Clients.Caller.SendAsync(SnapshotMessage, output.GetUpdate(), Context.ConnectionAborted);
}

internal sealed class DashboardUpdates(
    IHubContext<DashboardHub> dashboard,
    IHubContext<HardwareDiagnosticsHub> diagnostics,
    IHubContext<SimulatorLedHub> leds,
    DashboardState state,
    IHostEnvironment environment,
    ILogger<DashboardUpdates> logger) : BackgroundService
{
    private const int DiagnosticDeliveryCapacity = 128;
    private readonly Channel<bool> dashboardRefreshes = CreateDeliveryQueue<bool>(1);
    private readonly Channel<(HardwareEvent Input, DashboardSnapshot Snapshot)> diagnosticEvents =
        CreateDeliveryQueue<(HardwareEvent, DashboardSnapshot)>(DiagnosticDeliveryCapacity);
    private readonly Channel<LedOutputSnapshot> ledSnapshots = CreateDeliveryQueue<LedOutputSnapshot>(1);
    private readonly Lock ledQueueLock = new();
    private long latestLedRevision = -1;

    public void QueueState() => dashboardRefreshes.Writer.TryWrite(true);

    public void QueueHardwareEvent(HardwareEvent input, DashboardSnapshot snapshot)
    {
        if (environment.IsDevelopment())
            diagnosticEvents.Writer.TryWrite((input, snapshot));
    }

    public Task QueueLedSnapshot(LedOutputSnapshot snapshot)
    {
        lock (ledQueueLock)
        {
            if (snapshot.Revision > latestLedRevision)
            {
                latestLedRevision = snapshot.Revision;
                ledSnapshots.Writer.TryWrite(snapshot);
            }
        }

        return Task.CompletedTask;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(SendDashboardAsync(stoppingToken), SendDiagnosticsAsync(stoppingToken),
            SendQueuedAsync(ledSnapshots.Reader, (snapshot, token) =>
                leds.Clients.All.SendAsync(SimulatorLedHub.SnapshotMessage, snapshot, token), stoppingToken));

    private Task SendDashboardAsync(CancellationToken stoppingToken)
    {
        long lastRevision = -1;
        return SendQueuedAsync(dashboardRefreshes.Reader, async (_, token) =>
        {
            var snapshot = state.GetSnapshot();
            if (snapshot.Revision <= lastRevision)
                return;

            await dashboard.Clients.All.SendAsync("DashboardState", snapshot, token);
            lastRevision = snapshot.Revision;
        }, stoppingToken);
    }

    private Task SendDiagnosticsAsync(CancellationToken stoppingToken)
    {
        long lastHistoryRevision = 0;
        return SendQueuedAsync(diagnosticEvents.Reader, async (update, token) =>
        {
            var hardwareEvent = HardwareDiagnosticsHub.FormatEvent(update.Input);
            if (hardwareEvent is not null)
                await diagnostics.Clients.All.SendAsync("HardwareEvent",
                    new { hardwareEvent, dashboard = update.Snapshot }, token);

            var history = state.GetHardwareHistory();
            if (history.Revision <= lastHistoryRevision)
                return;

            await diagnostics.Clients.All.SendAsync(HardwareDiagnosticsHub.HistoryMessage,
                HardwareDiagnosticsHub.FormatHistory(history), token);
            lastHistoryRevision = history.Revision;
        }, stoppingToken);
    }

    private async Task SendQueuedAsync<T>(ChannelReader<T> reader, Func<T, CancellationToken, Task> send,
        CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in reader.ReadAllAsync(stoppingToken))
            {
                stoppingToken.ThrowIfCancellationRequested();
                try
                {
                    await send(item, stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "Real-time dashboard delivery failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Closing the host cancels pending sends and queue reads.
        }
    }

    private static Channel<T> CreateDeliveryQueue<T>(int capacity) =>
        Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
}
