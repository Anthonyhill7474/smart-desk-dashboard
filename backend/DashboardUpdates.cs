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
    DashboardState state,
    IHostEnvironment environment)
{
    public Task PublishStateAsync(DashboardSnapshot snapshot, CancellationToken cancellationToken) =>
        dashboard.Clients.All.SendAsync("DashboardState", snapshot, cancellationToken);

    public async Task PublishHardwareEventAsync(
        HardwareEvent input, DashboardSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return;

        var hardwareEvent = HardwareDiagnosticsHub.FormatEvent(input);
        if (hardwareEvent is not null)
            await diagnostics.Clients.All.SendAsync("HardwareEvent", new { hardwareEvent, dashboard = snapshot }, cancellationToken);

        var history = state.GetHardwareHistory();
        if (history.Revision > 0)
            await diagnostics.Clients.All.SendAsync(HardwareDiagnosticsHub.HistoryMessage,
                HardwareDiagnosticsHub.FormatHistory(history), cancellationToken);
    }
}
