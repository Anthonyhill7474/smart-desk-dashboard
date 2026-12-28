using SmartDeskDashboard.Api.Hardware;

internal sealed class HardwareEventConsumer(IHardwareProvider provider, HardwareEventDispatcher dispatcher)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var hardwareEvent in provider.ReadEventsAsync(stoppingToken))
                dispatcher.Dispatch(hardwareEvent);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host can cancel the reader during shutdown or a failed startup.
        }
    }
}
