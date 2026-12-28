using SmartDeskDashboard.Api.Hardware;

internal enum LedWriteResult
{
    Applied,
    InvalidLed,
    Unavailable
}

internal sealed record LedOutputSnapshot(long Revision, LedCommand[] Leds);

internal sealed class LedOutput(
    IHardwareProvider hardware, Func<LedOutputSnapshot, Task>? publish = null) : IDisposable
{
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly Lock snapshotLock = new();
    private readonly RgbColor[] colors = [RgbColor.Off, RgbColor.Off, RgbColor.Off];
    private long revision;

    public LedCommand[] GetSnapshot() => GetUpdate().Leds;

    public LedOutputSnapshot GetUpdate()
    {
        lock (snapshotLock)
            return Snapshot();
    }

    private LedOutputSnapshot Snapshot() => new(revision,
        [new(LedId.Led1, colors[0]), new(LedId.Led2, colors[1]), new(LedId.Led3, colors[2])]);

    public async ValueTask<LedWriteResult> SetAsync(LedCommand command, CancellationToken cancellationToken)
    {
        if (command.Led is < LedId.Led1 or > LedId.Led3)
            return LedWriteResult.InvalidLed;

        // Keep provider writes and application state commits in the same order.
        LedOutputSnapshot? update = null;
        await writes.WaitAsync(cancellationToken);
        try
        {
            if (!hardware.IsAvailable)
                return LedWriteResult.Unavailable;

            await hardware.SetLedAsync(command, cancellationToken);
            lock (snapshotLock)
            {
                var index = (int)command.Led - (int)LedId.Led1;
                if (colors[index] != command.Color)
                {
                    colors[index] = command.Color;
                    revision++;
                    if (publish is not null)
                        update = Snapshot();
                }
            }
        }
        catch (InvalidOperationException) when (!hardware.IsAvailable)
        {
            // Hardware can disconnect between the availability check and the write.
            return LedWriteResult.Unavailable;
        }
        finally
        {
            writes.Release();
        }

        // Each message contains the full state so clients can discard older revisions.
        if (update is not null && publish is not null)
            await publish(update);

        return LedWriteResult.Applied;
    }

    public void Dispose() => writes.Dispose();
}
