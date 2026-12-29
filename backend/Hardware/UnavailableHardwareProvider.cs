namespace SmartDeskDashboard.Api.Hardware;

internal sealed class UnavailableHardwareProvider : IHardwareProvider
{
    public bool IsAvailable => false;

    public ValueTask InitializeAsync(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(cancellationToken)
            : ValueTask.CompletedTask;

    public IAsyncEnumerable<HardwareEvent> ReadEventsAsync(CancellationToken cancellationToken) =>
        AsyncEnumerable.Empty<HardwareEvent>();

    public ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(cancellationToken)
            : ValueTask.FromException(new InvalidOperationException("Hardware is unavailable."));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
