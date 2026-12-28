using Microsoft.AspNetCore.SignalR;
using SmartDeskDashboard.Api.Hardware;

internal sealed class DashboardHub(DashboardState state) : Hub
{
    public override Task OnConnectedAsync() =>
        Clients.Caller.SendAsync("DashboardState", state.GetSnapshot(), Context.ConnectionAborted);
}

internal sealed class HardwareDiagnosticsHub(DashboardState state) : Hub
{
    public override Task OnConnectedAsync() =>
        Clients.Caller.SendAsync("DashboardState", state.GetSnapshot(), Context.ConnectionAborted);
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
    IHostEnvironment environment)
{
    public Task PublishStateAsync(DashboardSnapshot snapshot, CancellationToken cancellationToken) =>
        dashboard.Clients.All.SendAsync("DashboardState", snapshot, cancellationToken);

    public Task PublishHardwareEventAsync(
        HardwareEvent input, DashboardSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return Task.CompletedTask;

        object? hardwareEvent = input switch
        {
            ButtonEvent button => new { kind = "button", button = (int)button.Button, edge = button.Edge.ToString() },
            EncoderButtonEvent button => new { kind = "encoderButton", edge = button.Edge.ToString() },
            EncoderRotationEvent rotation => new { kind = "encoderRotation", direction = rotation.Direction.ToString() },
            HardwareAvailabilityChanged availability => new { kind = "availability", availability.IsAvailable },
            _ => null
        };

        return hardwareEvent is null ? Task.CompletedTask :
            diagnostics.Clients.All.SendAsync("HardwareEvent", new { hardwareEvent, dashboard = snapshot }, cancellationToken);
    }
}
