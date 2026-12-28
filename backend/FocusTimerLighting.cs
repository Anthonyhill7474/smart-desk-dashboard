using System.Threading.Channels;
using SmartDeskDashboard.Api.Hardware;

namespace SmartDeskDashboard.Api;

internal sealed class FocusTimerLighting(FocusTimer timer, HardwareEventDispatcher dispatcher, LedOutput output)
    : BackgroundService
{
    // A pending refresh reads the latest timer state. Transitions during a write schedule a new read.
    private readonly Channel<bool> refreshes = Channel.CreateBounded<bool>(1);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        timer.StatusChanged += RequestRefresh;
        dispatcher.EventDispatched += OnHardwareEvent;
        RequestRefresh();
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        timer.StatusChanged -= RequestRefresh;
        dispatcher.EventDispatched -= OnHardwareEvent;
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var indicationApplied = false;
        try
        {
            await foreach (var _ in refreshes.Reader.ReadAllAsync(stoppingToken))
            {
                var color = timer.GetSnapshot().Status switch
                {
                    FocusTimerStatus.Running => new RgbColor(0, 96, 255),
                    FocusTimerStatus.Paused => new RgbColor(255, 160, 0),
                    FocusTimerStatus.Completed => new RgbColor(0, 255, 64),
                    _ => RgbColor.Off
                };

                // Leave idle output alone until the timer has actually used the LED.
                if (color == RgbColor.Off && !indicationApplied)
                    continue;

                var result = await output.SetAsync(new LedCommand(LedId.Led3, color), stoppingToken);
                if (result == LedWriteResult.Applied)
                    indicationApplied = color != RgbColor.Off;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host can cancel the worker during shutdown or failed startup.
        }
    }

    private void RequestRefresh() => refreshes.Writer.TryWrite(true);

    private void OnHardwareEvent(HardwareEvent input)
    {
        if (input is HardwareAvailabilityChanged { IsAvailable: true })
            RequestRefresh();
    }
}
