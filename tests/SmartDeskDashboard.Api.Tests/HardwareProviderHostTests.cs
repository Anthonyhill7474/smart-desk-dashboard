using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HardwareProviderHostTests
{
    [Fact]
    public async Task DevelopmentHostStartsSimulatorAndDeliversEventsInOrder()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var provider = app.Services.GetRequiredService<IHardwareProvider>();
        var simulator = Assert.IsType<SimulatedHardwareProvider>(provider);
        Assert.False(provider.IsAvailable);
        await using var events = provider.ReadEventsAsync(token).GetAsyncEnumerator();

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

            await AssertNext(new HardwareAvailabilityChanged(true));
            foreach (var input in inputs)
                await AssertNext(input);
        }
        finally
        {
            await app.StopAsync(token);
        }

        Assert.False(provider.IsAvailable);
        await AssertNext(new HardwareAvailabilityChanged(false));
        Assert.False(await events.MoveNextAsync());

        async Task AssertNext(HardwareEvent expected)
        {
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(expected, events.Current);
        }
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
