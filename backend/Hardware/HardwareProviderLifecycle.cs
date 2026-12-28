namespace SmartDeskDashboard.Api.Hardware;

internal sealed class HardwareProviderLifecycle(IHardwareProvider provider) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        provider.InitializeAsync(cancellationToken).AsTask();

    public Task StopAsync(CancellationToken cancellationToken) =>
        provider.DisposeAsync().AsTask();
}
