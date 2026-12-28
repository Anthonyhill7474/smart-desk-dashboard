using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class SimulatedHardwareProviderTests
{
    [Fact]
    public async Task ReconnectionWaitsForCapacityWithoutLosingTransitionsOrAcceptingOfflineInput()
    {
        await using var provider = new SimulatedHardwareProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        await provider.InitializeAsync(token);
        var button = new ButtonEvent(ButtonId.Button4, InputEdge.Pressed);
        for (var index = 0; index < 127; index++)
            Assert.True(provider.TryPublishInput(button));

        Assert.True(provider.TrySetAvailability(false));
        Assert.True(provider.TrySetAvailability(false));
        Assert.False(provider.TrySetAvailability(true));
        Assert.False(provider.IsAvailable);
        Assert.False(provider.TryPublishInput(button));
        Assert.False(provider.TryPublishEncoderClick());

        await using var events = provider.ReadEventsAsync(token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new HardwareAvailabilityChanged(true), events.Current);
        Assert.False(provider.TrySetAvailability(true));
        for (var index = 0; index < 127; index++)
        {
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(button, events.Current);
        }

        Assert.True(provider.TrySetAvailability(true));
        Assert.True(provider.TrySetAvailability(true));
        Assert.True(provider.IsAvailable);
        Assert.True(provider.TryPublishEncoderClick());
        await provider.DisposeAsync();
        Assert.False(provider.TrySetAvailability(true));

        HardwareEvent[] expected =
        [
            new HardwareAvailabilityChanged(false), new HardwareAvailabilityChanged(true),
            new EncoderButtonEvent(InputEdge.Pressed), new EncoderButtonEvent(InputEdge.Released),
            new HardwareAvailabilityChanged(false)
        ];
        foreach (var hardwareEvent in expected)
        {
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(hardwareEvent, events.Current);
        }
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task CancellingAnIdleReadLeavesProviderAvailable()
    {
        await using var provider = new SimulatedHardwareProvider();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await provider.InitializeAsync(cancellation.Token);
        await using var events = provider.ReadEventsAsync(cancellation.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new HardwareAvailabilityChanged(true), events.Current);

        var pendingRead = events.MoveNextAsync();
        Assert.False(pendingRead.IsCompleted);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingRead.AsTask());
        Assert.True(provider.IsAvailable);
    }

    [Fact]
    public async Task DisposalDrainsQueuedEventsAndReportsDisconnectEvenWhenQueueIsFull()
    {
        await using var provider = new SimulatedHardwareProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var button = new ButtonEvent(ButtonId.Button1, InputEdge.Pressed);
        Assert.False(provider.TryPublishInput(button));
        await provider.InitializeAsync(token);
        await provider.InitializeAsync(token);
        Assert.False(provider.TryPublishInput(new HardwareAvailabilityChanged(false)));
        for (var index = 0; index < 127; index++)
            Assert.True(provider.TryPublishInput(button));
        Assert.False(provider.TryPublishInput(button));

        await provider.DisposeAsync();
        Assert.False(provider.IsAvailable);
        Assert.False(provider.TryPublishInput(button));
        var received = new List<HardwareEvent>();
        await foreach (var hardwareEvent in provider.ReadEventsAsync(token))
            received.Add(hardwareEvent);

        Assert.Equal(new HardwareAvailabilityChanged(true), received[0]);
        Assert.Equal(new HardwareAvailabilityChanged(false), received[^1]);
        Assert.Equal(129, received.Count);
        Assert.All(received.Skip(1).SkipLast(1), hardwareEvent => Assert.Equal(button, hardwareEvent));
    }

    [Fact]
    public async Task EncoderClickQueuesBothEdgesOnlyWhenThereIsRoomForBoth()
    {
        await using var provider = new SimulatedHardwareProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        Assert.False(provider.TryPublishEncoderClick());
        await provider.InitializeAsync(token);

        var rotation = new EncoderRotationEvent(EncoderDirection.Clockwise);
        for (var index = 0; index < 126; index++)
            Assert.True(provider.TryPublishInput(rotation));
        Assert.False(provider.TryPublishEncoderClick());

        await using var events = provider.ReadEventsAsync(token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new HardwareAvailabilityChanged(true), events.Current);
        Assert.True(provider.TryPublishEncoderClick());
        Assert.False(provider.TryPublishInput(rotation));
        await provider.DisposeAsync();
        Assert.False(provider.TryPublishEncoderClick());

        for (var index = 0; index < 126; index++)
        {
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(rotation, events.Current);
        }
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new EncoderButtonEvent(InputEdge.Pressed), events.Current);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new EncoderButtonEvent(InputEdge.Released), events.Current);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new HardwareAvailabilityChanged(false), events.Current);
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task SimulatedLedWritesTargetOneLedAndRequireAvailableHardware()
    {
        await using var provider = new SimulatedHardwareProvider();
        var red = new RgbColor(255, 0, 0);
        var command = new LedCommand(LedId.Led2, red);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SetLedAsync(command, CancellationToken.None).AsTask());

        await provider.InitializeAsync(CancellationToken.None);
        await provider.SetLedAsync(command, CancellationToken.None);

        Assert.Equal(red, provider.GetLedColor(LedId.Led2));
        Assert.Equal(RgbColor.Off, provider.GetLedColor(LedId.Led1));
        Assert.Equal(RgbColor.Off, provider.GetLedColor(LedId.Led3));
    }
}
