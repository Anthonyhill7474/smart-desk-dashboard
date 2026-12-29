using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HardwareProviderHostTests
{
    [Fact]
    public async Task DevelopmentHostStartsSimulatorAndDispatchesEventsInOrder()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated",
                "--Hardware:EventHistoryCapacity", "3", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var provider = app.Services.GetRequiredService<IHardwareProvider>();
        var simulator = Assert.IsType<SimulatedHardwareProvider>(provider);
        Assert.False(provider.IsAvailable);
        var dispatcher = app.Services.GetRequiredService<HardwareEventDispatcher>();
        var dispatched = Channel.CreateUnbounded<HardwareEvent>();
        dispatcher.EventDispatched += hardwareEvent => dispatched.Writer.TryWrite(hardwareEvent);

        await app.StartAsync(token);
        try
        {
            Assert.True(provider.IsAvailable);
            Assert.Same(provider, app.Services.GetRequiredService<IHardwareProvider>());
            HardwareEvent[] inputs =
            [
                new ButtonEvent(ButtonId.Button5, InputEdge.Pressed),
                new EncoderRotationEvent(EncoderDirection.CounterClockwise),
                new EncoderButtonEvent(InputEdge.Pressed),
                new ButtonEvent(ButtonId.Button5, InputEdge.Released),
                new EncoderRotationEvent(EncoderDirection.Clockwise),
                new EncoderButtonEvent(InputEdge.Released)
            ];
            foreach (var input in inputs)
                Assert.True(simulator.TryPublishInput(input));

            Assert.Equal(new HardwareAvailabilityChanged(true), await dispatched.Reader.ReadAsync(token));
            foreach (var input in inputs)
                Assert.Same(input, await dispatched.Reader.ReadAsync(token));

            Assert.Equal(inputs[^3..], dispatcher.GetRecentEvents());
        }
        finally
        {
            await app.StopAsync(token);
        }

        Assert.False(provider.IsAvailable);
        await using var events = provider.ReadEventsAsync(token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(new HardwareAvailabilityChanged(false), events.Current);
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task DefaultProductionHostStartsWithUnavailableHardware()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        try
        {
            var provider = Assert.IsType<UnavailableHardwareProvider>(
                app.Services.GetRequiredService<IHardwareProvider>());
            Assert.False(provider.IsAvailable);
            await using var events = provider.ReadEventsAsync(token).GetAsyncEnumerator();
            Assert.False(await events.MoveNextAsync());
        }
        finally
        {
            await app.StopAsync(token);
        }
    }

    [Theory]
    [InlineData("Production", "Simulated")]
    [InlineData("Development", "")]
    [InlineData("Development", "Unknown")]
    public async Task UnavailableProviderIsUsedOutsideSupportedConfiguration(string environment, string selection)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--Hardware:Provider", selection]);
        Assert.IsType<UnavailableHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());
    }
}
