using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class LedOutputTests
{
    internal static LedOutput CreateOutput(IHardwareProvider provider, Func<LedOutputSnapshot, Task>? publish = null) =>
        new(async (command, cancellationToken) =>
        {
            if (!provider.IsAvailable)
                return false;
            await provider.SetLedAsync(command, cancellationToken);
            return true;
        }, publish);

    [Fact]
    public async Task UpdatingOrTurningOffOneLedPreservesTheOtherColors()
    {
        await using var hardware = new SimulatedHardwareProvider();
        await hardware.InitializeAsync(CancellationToken.None);
        using var output = CreateOutput(hardware);
        Assert.Equal(3, output.GetSnapshot().Length);
        Assert.All(output.GetSnapshot(), led => Assert.Equal(RgbColor.Off, led.Color));

        var first = new LedCommand(LedId.Led1, new RgbColor(255, 16, 0));
        var second = new LedCommand(LedId.Led2, new RgbColor(0, 255, 32));
        var third = new LedCommand(LedId.Led3, new RgbColor(48, 0, 255));
        foreach (var command in new[] { first, second, third })
            Assert.Equal(LedWriteResult.Applied, await output.SetAsync(command, CancellationToken.None));

        AssertColors(second);
        var changed = second with { Color = new RgbColor(10, 20, 30) };
        Assert.Equal(LedWriteResult.Applied, await output.SetAsync(changed, CancellationToken.None));
        AssertColors(changed);
        var off = second with { Color = RgbColor.Off };
        Assert.Equal(LedWriteResult.Applied, await output.SetAsync(off, CancellationToken.None));
        AssertColors(off);

        void AssertColors(LedCommand middle)
        {
            Assert.Equal(new[] { first, middle, third }, output.GetSnapshot());
            foreach (var led in new[] { first, middle, third })
                Assert.Equal(led.Color, hardware.GetLedColor(led.Led));
        }
    }

    [Fact]
    public async Task PublishesFullSnapshotsOnlyForAppliedColorChanges()
    {
        await using var hardware = new SimulatedHardwareProvider();
        await hardware.InitializeAsync(CancellationToken.None);
        var published = new List<LedOutputSnapshot>();
        using var output = CreateOutput(hardware, snapshot =>
        {
            published.Add(snapshot);
            return Task.CompletedTask;
        });
        var initial = output.GetUpdate();
        var command = new LedCommand(LedId.Led2, new RgbColor(1, 2, 3));
        Assert.Equal(0, initial.Revision);
        await output.SetAsync(command, CancellationToken.None);
        await output.SetAsync(command, CancellationToken.None);
        await output.SetAsync(command with { Led = (LedId)4 }, CancellationToken.None);
        var on = Assert.Single(published);
        Assert.Equal(1, on.Revision);
        Assert.Equal(new[] { initial.Leds[0], command, initial.Leds[2] }, on.Leds);

        await output.SetAsync(command with { Color = RgbColor.Off }, CancellationToken.None);
        await hardware.DisposeAsync();
        Assert.Equal(LedWriteResult.Unavailable, await output.SetAsync(command, CancellationToken.None));
        Assert.Equal(2, published.Count);
        Assert.Equal(2, published[1].Revision);
        Assert.Equal(initial.Leds, published[1].Leds);
        Assert.Equal(2, output.GetUpdate().Revision);
        Assert.Equal(initial.Leds, output.GetUpdate().Leds);
    }

    [Fact]
    public async Task InvalidIdAndUnavailableProviderPreserveTheLastAppliedColor()
    {
        await using var hardware = new SimulatedHardwareProvider();
        await hardware.InitializeAsync(CancellationToken.None);
        using var output = CreateOutput(hardware);
        var command = new LedCommand(LedId.Led3, new RgbColor(1, 2, 3));
        Assert.Equal(LedWriteResult.Applied, await output.SetAsync(command, CancellationToken.None));
        var expected = output.GetSnapshot();

        Assert.Equal(LedWriteResult.InvalidLed, await output.SetAsync(
            command with { Led = (LedId)4 }, CancellationToken.None));
        Assert.Equal(expected, output.GetSnapshot());

        await hardware.DisposeAsync();
        Assert.Equal(LedWriteResult.Unavailable, await output.SetAsync(
            command with { Color = RgbColor.Off }, CancellationToken.None));
        Assert.Equal(expected, output.GetSnapshot());
        Assert.Equal(command.Color, hardware.GetLedColor(command.Led));
    }
}
