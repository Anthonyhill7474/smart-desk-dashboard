using SmartDeskDashboard.Api.Hardware;

internal enum LedWriteResult
{
    Applied,
    InvalidLed,
    Unavailable
}

internal sealed class LedOutput(IHardwareProvider hardware) : IDisposable
{
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly Lock snapshotLock = new();
    private readonly RgbColor[] colors = [RgbColor.Off, RgbColor.Off, RgbColor.Off];

    public LedCommand[] GetSnapshot()
    {
        lock (snapshotLock)
        {
            return
            [
                new(LedId.Led1, colors[0]),
                new(LedId.Led2, colors[1]),
                new(LedId.Led3, colors[2])
            ];
        }
    }

    public async ValueTask<LedWriteResult> SetAsync(LedCommand command, CancellationToken cancellationToken)
    {
        if (command.Led is < LedId.Led1 or > LedId.Led3)
            return LedWriteResult.InvalidLed;

        // Keep provider writes and application state commits in the same order.
        await writes.WaitAsync(cancellationToken);
        try
        {
            if (!hardware.IsAvailable)
                return LedWriteResult.Unavailable;

            await hardware.SetLedAsync(command, cancellationToken);
            lock (snapshotLock)
                colors[(int)command.Led - (int)LedId.Led1] = command.Color;

            return LedWriteResult.Applied;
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
    }

    public void Dispose() => writes.Dispose();
}
