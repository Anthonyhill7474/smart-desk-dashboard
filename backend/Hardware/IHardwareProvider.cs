namespace SmartDeskDashboard.Api.Hardware;

internal interface IHardwareProvider : IAsyncDisposable
{
    bool IsAvailable { get; }

    ValueTask InitializeAsync(CancellationToken cancellationToken);

    // One application consumer reads events in order. Cancellation stops the read,
    // and disposal releases provider resources and completes the stream.
    IAsyncEnumerable<HardwareEvent> ReadEventsAsync(CancellationToken cancellationToken);

    // An unavailable provider rejects a write with InvalidOperationException.
    ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken);
}
