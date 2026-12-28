using SmartDeskDashboard.Api.Hardware;

internal sealed class HardwareEventConsumer(IHardwareProvider provider, DashboardState state, DashboardUpdates updates)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var hardwareEvent in provider.ReadEventsAsync(stoppingToken))
            {
                var (snapshot, changed) = state.Dispatch(hardwareEvent);
                if (changed)
                    await updates.PublishStateAsync(snapshot, stoppingToken);

                await updates.PublishHardwareEventAsync(hardwareEvent, snapshot, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host can cancel the reader during shutdown or a failed startup.
        }
    }
}
