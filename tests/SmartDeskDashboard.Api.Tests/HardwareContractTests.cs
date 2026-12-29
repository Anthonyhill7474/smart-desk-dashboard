using System.Threading.Channels;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HardwareContractTests
{
    [Fact]
    public async Task ProviderReportsLogicalInputAndAvailabilityThroughItsLifecycle()
    {
        var fake = new FakeHardwareProvider();
        await using IHardwareProvider provider = fake;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var cancellationToken = timeout.Token;
        await using var events = provider.ReadEventsAsync(cancellationToken).GetAsyncEnumerator();

        Assert.False(provider.IsAvailable);
        await provider.InitializeAsync(cancellationToken);
        Assert.True(provider.IsAvailable);
        await AssertNextEvent(new HardwareAvailabilityChanged(true));

        var buttons = Enum.GetValues<ButtonId>();
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, buttons.Select(button => (int)button));
        foreach (var button in buttons)
        {
            await PublishAndRead(new ButtonEvent(button, InputEdge.Pressed));
            await PublishAndRead(new ButtonEvent(button, InputEdge.Released));
        }

        await PublishAndRead(new EncoderRotationEvent(EncoderDirection.Clockwise));
        await PublishAndRead(new EncoderRotationEvent(EncoderDirection.CounterClockwise));
        await PublishAndRead(new EncoderButtonEvent(InputEdge.Pressed));
        await PublishAndRead(new EncoderButtonEvent(InputEdge.Released));

        await provider.DisposeAsync();
        Assert.False(provider.IsAvailable);
        await AssertNextEvent(new HardwareAvailabilityChanged(false));
        Assert.False(await events.MoveNextAsync());

        async Task PublishAndRead(HardwareEvent input)
        {
            fake.Publish(input);
            await AssertNextEvent(input);
        }

        async Task AssertNextEvent(HardwareEvent expected)
        {
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(expected, events.Current);
        }
    }

    [Fact]
    public async Task ProviderCanSetThreeLedColorsAndTurnEachOffIndependently()
    {
        var fake = new FakeHardwareProvider();
        await using IHardwareProvider provider = fake;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var cancellationToken = timeout.Token;
        await provider.InitializeAsync(cancellationToken);

        var leds = Enum.GetValues<LedId>();
        Assert.Equal(new[] { 1, 2, 3 }, leds.Select(led => (int)led));
        RgbColor[] colors = [new(255, 32, 0), new(0, 255, 64), new(16, 0, 255)];
        for (var index = 0; index < leds.Length; index++)
        {
            await provider.SetLedAsync(new LedCommand(leds[index], colors[index]), cancellationToken);
        }
        Assert.Equal(colors, leds.Select(led => fake.LedColors[led]));

        var off = new RgbColor(0, 0, 0);
        for (var index = 0; index < leds.Length; index++)
        {
            await provider.SetLedAsync(new LedCommand(leds[index], RgbColor.Off), cancellationToken);
            Assert.Equal(colors.Select((color, position) => position <= index ? off : color),
                leds.Select(led => fake.LedColors[led]));
        }
    }

    private sealed class FakeHardwareProvider : IHardwareProvider
    {
        private readonly Channel<HardwareEvent> events = Channel.CreateBounded<HardwareEvent>(2);

        public bool IsAvailable { get; private set; }

        public Dictionary<LedId, RgbColor> LedColors { get; } = new();

        public ValueTask InitializeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IsAvailable = true;
            Publish(new HardwareAvailabilityChanged(true));
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<HardwareEvent> ReadEventsAsync(CancellationToken cancellationToken) =>
            events.Reader.ReadAllAsync(cancellationToken);

        public ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LedColors[command.Led] = command.Color;
            return ValueTask.CompletedTask;
        }

        public void Publish(HardwareEvent hardwareEvent) =>
            Assert.True(events.Writer.TryWrite(hardwareEvent));

        public ValueTask DisposeAsync()
        {
            if (IsAvailable)
            {
                IsAvailable = false;
                Publish(new HardwareAvailabilityChanged(false));
                events.Writer.Complete();
            }

            return ValueTask.CompletedTask;
        }
    }
}
