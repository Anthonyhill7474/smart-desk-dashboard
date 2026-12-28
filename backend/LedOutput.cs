using SmartDeskDashboard.Api.Hardware;

internal enum LedWriteResult
{
    Applied,
    InvalidLed,
    Unavailable
}

internal sealed record LedOutputSnapshot(long Revision, LedCommand[] Leds, LedId[] OverriddenLeds);

internal sealed class LedOutput(
    IHardwareProvider hardware, Func<LedOutputSnapshot, Task>? publish = null) : IDisposable
{
    private static readonly LedId[] LedIds = [LedId.Led1, LedId.Led2, LedId.Led3];
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly Lock snapshotLock = new();
    private readonly RgbColor[] colors = new RgbColor[LedIds.Length];
    private readonly RgbColor[] applicationColors = new RgbColor[LedIds.Length];
    private readonly RgbColor?[] overrides = new RgbColor?[LedIds.Length];
    private long revision;

    public LedCommand[] GetSnapshot() => GetUpdate().Leds;

    public LedOutputSnapshot GetUpdate()
    {
        lock (snapshotLock)
            return Snapshot();
    }

    private LedOutputSnapshot Snapshot() => new(revision,
        LedIds.Select(led => new LedCommand(led, colors[IndexOf(led)])).ToArray(),
        LedIds.Where(led => overrides[IndexOf(led)].HasValue).ToArray());

    public ValueTask<LedWriteResult> SetAsync(LedCommand command, CancellationToken cancellationToken) =>
        WriteAsync([command.Led], command.Color, diagnostic: false, cancellationToken);

    public ValueTask<LedWriteResult> SetOverrideAsync(LedCommand command, CancellationToken cancellationToken) =>
        WriteAsync([command.Led], command.Color, diagnostic: true, cancellationToken);

    public ValueTask<LedWriteResult> OverrideAllOffAsync(CancellationToken cancellationToken) =>
        WriteAsync(LedIds, RgbColor.Off, diagnostic: true, cancellationToken);

    public ValueTask<LedWriteResult> ClearOverridesAsync(CancellationToken cancellationToken) =>
        WriteAsync(LedIds, null, diagnostic: true, cancellationToken);

    private async ValueTask<LedWriteResult> WriteAsync(
        LedId[] leds, RgbColor? color, bool diagnostic, CancellationToken cancellationToken)
    {
        if (leds.Any(led => led is < LedId.Led1 or > LedId.Led3))
            return LedWriteResult.InvalidLed;

        LedOutputSnapshot? update = null;
        var result = LedWriteResult.Applied;
        var changed = false;
        await writes.WaitAsync(cancellationToken);
        try
        {
            foreach (var led in leds)
            {
                var index = IndexOf(led);
                if (!diagnostic)
                {
                    applicationColors[index] = color.GetValueOrDefault();
                    if (overrides[index].HasValue)
                        continue;
                }
                else if (color is null && !overrides[index].HasValue)
                {
                    continue;
                }

                if (!hardware.IsAvailable)
                {
                    result = LedWriteResult.Unavailable;
                    break;
                }

                var effective = color ?? applicationColors[index];
                // Once a diagnostic command starts, finish it even if the HTTP client disconnects.
                await hardware.SetLedAsync(new LedCommand(led, effective),
                    diagnostic ? CancellationToken.None : cancellationToken);
                lock (snapshotLock)
                {
                    if (colors[index] != effective || (diagnostic && overrides[index] != color))
                    {
                        colors[index] = effective;
                        if (diagnostic)
                            overrides[index] = color;
                        revision++;
                        changed = true;
                    }
                }
            }
        }
        catch (InvalidOperationException) when (!hardware.IsAvailable)
        {
            result = LedWriteResult.Unavailable;
        }
        finally
        {
            if (changed && publish is not null)
                update = GetUpdate();
            writes.Release();
        }

        // A complete snapshot also reports any writes applied before a mid-command disconnect.
        if (update is not null && publish is not null)
            await publish(update);

        return result;
    }

    private static int IndexOf(LedId led) => (int)led - (int)LedId.Led1;

    public void Dispose() => writes.Dispose();
}
