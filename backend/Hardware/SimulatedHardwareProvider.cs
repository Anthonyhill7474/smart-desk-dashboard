using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace SmartDeskDashboard.Api.Hardware;

internal sealed class SimulatedHardwareProvider : IHardwareProvider
{
    private const int PendingEventLimit = 128;
    private readonly object gate = new();
    // Input and queued availability changes share 128 slots. Only a disconnect can use the extra slot.
    // Keep the default Wait mode so a failed TryWrite rejects the new event without evicting an older one.
    private readonly Channel<HardwareEvent> events = Channel.CreateBounded<HardwareEvent>(PendingEventLimit + 1);
    private readonly RgbColor[] ledColors = new RgbColor[3];
    private volatile bool isAvailable;
    private bool disposed;

    public bool IsAvailable => isAvailable;

    public ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!SetAvailability(true))
                throw new InvalidOperationException("The simulator event queue is full.");
        }

        return ValueTask.CompletedTask;
    }

    public bool TrySetAvailability(bool available)
    {
        lock (gate)
        {
            return !disposed && SetAvailability(available);
        }
    }

    private bool SetAvailability(bool available)
    {
        if (isAvailable == available)
            return true;

        // Reconnection must leave room for a subsequent disconnect.
        if (available && events.Reader.Count >= PendingEventLimit)
            return false;

        isAvailable = available;
        return events.Writer.TryWrite(new HardwareAvailabilityChanged(available));
    }

    public bool TryPublishInput(HardwareEvent input)
    {
        if (input is not (ButtonEvent or EncoderRotationEvent or EncoderButtonEvent))
            return false;

        lock (gate)
        {
            return isAvailable && events.Reader.Count < PendingEventLimit && events.Writer.TryWrite(input);
        }
    }

    public bool TryPublishEncoderClick()
    {
        lock (gate)
        {
            if (!isAvailable || events.Reader.Count > PendingEventLimit - 2)
                return false;

            // Other writers share the lock, and the reader can only free capacity.
            events.Writer.TryWrite(new EncoderButtonEvent(InputEdge.Pressed));
            events.Writer.TryWrite(new EncoderButtonEvent(InputEdge.Released));
            return true;
        }
    }

    public async IAsyncEnumerable<HardwareEvent> ReadEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await events.Reader.WaitToReadAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (events.Reader.TryRead(out var hardwareEvent))
                yield return hardwareEvent;
        }
    }

    public ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!isAvailable)
                return ValueTask.FromException(new InvalidOperationException("Hardware is unavailable."));

            ledColors[GetLedIndex(command.Led)] = command.Color;
        }

        return ValueTask.CompletedTask;
    }

    public RgbColor GetLedColor(LedId led)
    {
        lock (gate)
        {
            return ledColors[GetLedIndex(led)];
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (!disposed)
            {
                disposed = true;
                SetAvailability(false);
                events.Writer.Complete();
            }
        }

        return ValueTask.CompletedTask;
    }

    private static int GetLedIndex(LedId led) =>
        led is >= LedId.Led1 and <= LedId.Led3
            ? (int)led - (int)LedId.Led1
            : throw new ArgumentOutOfRangeException(nameof(led));
}
