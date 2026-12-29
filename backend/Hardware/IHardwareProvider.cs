namespace SmartDeskDashboard.Api.Hardware;

internal interface IHardwareProvider : IAsyncDisposable
{
    // The availability snapshot is safe to read concurrently and does not throw.
    bool IsAvailable { get; }

    // A retry can follow a failed initialization, read, or write. Reinitialization must
    // handle resources left by the previous attempt without requiring final disposal.
    ValueTask InitializeAsync(CancellationToken cancellationToken);

    // One application consumer reads events in order. Cancellation stops the read,
    // and disposal releases provider resources and completes the stream.
    IAsyncEnumerable<HardwareEvent> ReadEventsAsync(CancellationToken cancellationToken);

    // An unavailable provider rejects a write with InvalidOperationException.
    ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken);
}
