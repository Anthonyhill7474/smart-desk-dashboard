using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HardwareEventProcessingTests
{
    [Fact]
    public async Task HistoryDropsOldestEntriesAndReturnsAnIndependentSnapshot()
    {
        var dispatcher = new HardwareEventDispatcher(2, new GlobalNavigationControls(new DashboardNavigation()));
        var connected = new HardwareAvailabilityChanged(true);
        var pressed = new ButtonEvent(ButtonId.Button1, InputEdge.Pressed);
        var released = new ButtonEvent(ButtonId.Button1, InputEdge.Released);

        await dispatcher.DispatchAsync(connected);
        await dispatcher.DispatchAsync(pressed);
        var fullHistory = dispatcher.GetRecentEvents();
        await dispatcher.DispatchAsync(released);

        Assert.Equal(new HardwareEvent[] { connected, pressed }, fullHistory);
        Assert.Equal(new HardwareEvent[] { pressed, released }, dispatcher.GetRecentEvents());
    }

    [Fact]
    public async Task ProductionDispatcherDeliversEventsWithoutRetainingHistory()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--Hardware:EventHistoryCapacity", "3"]);
        var dispatcher = app.Services.GetRequiredService<HardwareEventDispatcher>();
        var received = new List<HardwareEvent>();
        dispatcher.EventDispatched += received.Add;
        var input = new EncoderRotationEvent(EncoderDirection.Clockwise);

        await dispatcher.DispatchAsync(input);

        Assert.Same(input, Assert.Single(received));
        Assert.Empty(dispatcher.GetRecentEvents());
    }

    [Fact]
    public async Task FakeProviderCanDriveAnApplicationActionAndTheHostStopsItsReader()
    {
        var input = new EncoderButtonEvent(InputEdge.Pressed);
        var provider = new FakeHardwareProvider(input);
        var navigation = new DashboardNavigation();
        var dispatcher = new HardwareEventDispatcher(0, new GlobalNavigationControls(navigation));
        navigation.SelectPage("spotify");
        var action = new TaskCompletionSource<NavigationSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.EventDispatched += hardwareEvent =>
        {
            if (ReferenceEquals(input, hardwareEvent))
                action.TrySetResult(navigation.GoHome());
        };

        var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IHardwareProvider>(provider);
                services.AddSingleton(new DashboardState(navigation, dispatcher));
                services.AddSingleton<DashboardUpdates>();
                services.AddSignalR();
                services.AddHostedService<HardwareEventConsumer>();
            })
            .Build();
        await using var hostDisposal = (IAsyncDisposable)host;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await host.StartAsync(timeout.Token);
        try
        {
            Assert.Equal("home", (await action.Task.WaitAsync(timeout.Token)).ActivePageId);
            Assert.False(provider.ReadStopped);
        }
        finally
        {
            await host.StopAsync(timeout.Token);
        }

        var consumer = Assert.Single(host.Services.GetServices<IHostedService>().OfType<HardwareEventConsumer>());
        Assert.Equal(TaskStatus.RanToCompletion, consumer.ExecuteTask?.Status);
        Assert.True(provider.ReadStopped);
        Assert.False(provider.IsAvailable);
    }

    private sealed class FakeHardwareProvider(HardwareEvent input) : IHardwareProvider
    {
        public bool IsAvailable { get; private set; }
        public bool ReadStopped { get; private set; }

        public ValueTask InitializeAsync(CancellationToken cancellationToken)
        {
            IsAvailable = true;
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<HardwareEvent> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Assert.True(IsAvailable);
            try
            {
                yield return input;
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                ReadStopped = true;
            }
        }

        public ValueTask DisposeAsync()
        {
            Assert.True(ReadStopped);
            IsAvailable = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask SetLedAsync(LedCommand command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
