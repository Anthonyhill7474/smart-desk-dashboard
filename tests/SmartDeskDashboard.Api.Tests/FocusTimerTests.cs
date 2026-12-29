using System.Threading.Channels;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class FocusTimerTests
{
    [Fact]
    public async Task LightingFollowsTheTimerAndAppliesTheCurrentStateAfterRecovery()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var clock = new FocusClock();
        using var timer = new FocusTimer(clock);
        var dispatcher = new HardwareEventDispatcher(0, new GlobalNavigationControls(new DashboardNavigation()));
        await using var hardware = new SimulatedHardwareProvider();
        await hardware.InitializeAsync(token);
        var updates = Channel.CreateUnbounded<LedOutputSnapshot>();
        using var output = LedOutputTests.CreateOutput(hardware, update =>
        {
            updates.Writer.TryWrite(update);
            return Task.CompletedTask;
        });
        using var lighting = new FocusTimerLighting(timer, dispatcher, output);
        await lighting.StartAsync(token);
        try
        {
            var running = new RgbColor(0, 96, 255);
            var paused = new RgbColor(255, 160, 0);
            var complete = new RgbColor(0, 255, 64);
            timer.SetDuration(2);
            timer.Apply(FocusTimerAction.Start);
            await AssertNextColor(running);
            timer.Apply(FocusTimerAction.Pause);
            await AssertNextColor(paused);
            timer.Apply(FocusTimerAction.Resume);
            await AssertNextColor(running);
            clock.Advance(2_000);
            await AssertNextColor(complete);
            timer.Apply(FocusTimerAction.Reset);
            await AssertNextColor(RgbColor.Off);

            timer.Apply(FocusTimerAction.Start);
            await AssertNextColor(running);
            await ChangeAvailability(false);
            var lastApplied = output.GetUpdate();
            clock.Advance(2_000);
            Assert.Equal(FocusTimerStatus.Completed, timer.GetSnapshot().Status);
            Assert.Equal(lastApplied.Revision, output.GetUpdate().Revision);
            Assert.Equal(running, hardware.GetLedColor(LedId.Led3));
            await ChangeAvailability(true);
            await AssertNextColor(complete);

            await ChangeAvailability(false);
            timer.Apply(FocusTimerAction.Reset);
            Assert.Equal(complete, output.GetSnapshot()[2].Color);
            await ChangeAvailability(true);
            await AssertNextColor(RgbColor.Off);
        }
        finally
        {
            await lighting.StopAsync(CancellationToken.None);
        }

        async Task ChangeAvailability(bool available)
        {
            Assert.True(hardware.TrySetAvailability(available));
            await dispatcher.DispatchAsync(new HardwareAvailabilityChanged(available));
        }

        async Task AssertNextColor(RgbColor expected)
        {
            var update = await updates.Reader.ReadAsync(token);
            Assert.Equal(new LedCommand(LedId.Led3, expected), update.Leds[2]);
            Assert.Equal(expected, hardware.GetLedColor(LedId.Led3));
        }
    }

    [Fact]
    public void ReadsAdvanceTheSameSessionAndPausedTimeDoesNotCount()
    {
        var clock = new FocusClock();
        using var timer = new FocusTimer(clock);
        Assert.Equal(1_500_000, timer.GetSnapshot().RemainingMs);
        Assert.Equal(new FocusTimerSnapshot(0, FocusTimerStatus.Idle, 10, 10_000), timer.SetDuration(10));

        var started = timer.Apply(FocusTimerAction.Start);
        Assert.Equal(new FocusTimerSnapshot(1, FocusTimerStatus.Running, 10, 10_000), started);
        var firstRead = timer.GetSnapshot();
        clock.Advance(1_250);
        var secondRead = firstRead with { RemainingMs = 8_750 };
        Assert.Equal(secondRead, timer.GetSnapshot());
        Assert.Equal(secondRead, timer.Apply(FocusTimerAction.Start));
        Assert.Null(timer.SetDuration(20));
        var paused = secondRead with { Status = FocusTimerStatus.Paused };
        Assert.Equal(paused, timer.Apply(FocusTimerAction.Pause));

        clock.Advance(20_000);
        Assert.Equal(paused, timer.GetSnapshot());
        Assert.Null(timer.SetDuration(20));
        Assert.Equal(secondRead, timer.Apply(FocusTimerAction.Resume));
        clock.Advance(2_250);
        Assert.Equal(secondRead with { RemainingMs = 6_500 }, timer.GetSnapshot());
        Assert.Equal(started with { Status = FocusTimerStatus.Idle }, timer.Apply(FocusTimerAction.Reset));
        clock.Advance(20_000);
        Assert.Equal(FocusTimerStatus.Idle, timer.GetSnapshot().Status);
    }

    [Fact]
    public void DeadlineSignalsExactlyOncePerCompletedSessionWithoutARead()
    {
        var clock = new FocusClock();
        using var timer = new FocusTimer(clock);
        var completions = new List<FocusTimerSnapshot>();
        timer.SessionCompleted += completions.Add;
        timer.SetDuration(2);
        var first = timer.Apply(FocusTimerAction.Start);
        clock.Advance(1_999);
        Assert.Empty(completions);
        Assert.Equal(1, timer.GetSnapshot().RemainingMs);
        timer.Apply(FocusTimerAction.Pause);
        clock.Advance(10_000);
        Assert.Empty(completions);
        Assert.Equal(1, timer.Apply(FocusTimerAction.Resume).RemainingMs);
        clock.Advance(1);
        var completed = first with { Status = FocusTimerStatus.Completed, RemainingMs = 0 };
        Assert.Equal(completed, Assert.Single(completions));
        clock.Advance(60_000);
        Assert.Equal(completed, timer.GetSnapshot());
        Assert.Equal(completed, timer.Apply(FocusTimerAction.Pause));
        Assert.Equal(completed, timer.Apply(FocusTimerAction.Resume));
        Assert.Single(completions);

        var second = timer.Apply(FocusTimerAction.Start);
        clock.Advance(500);
        timer.Apply(FocusTimerAction.Reset);
        clock.Advance(5_000);
        Assert.Single(completions);

        var third = timer.Apply(FocusTimerAction.Start);
        Assert.True(third.SessionId > second.SessionId);
        clock.Advance(5_000);
        Assert.Equal(completed with { SessionId = third.SessionId }, timer.GetSnapshot());
        Assert.Equal(new[] { first.SessionId, third.SessionId }, completions.Select(item => item.SessionId));
    }

    [Fact]
    public void AReadAtTheDeadlineCompletesTheSessionEvenIfTheCallbackIsLate()
    {
        var clock = new FocusClock();
        using var timer = new FocusTimer(clock);
        var completions = new List<FocusTimerSnapshot>();
        timer.SessionCompleted += completions.Add;
        timer.SetDuration(2);
        timer.Apply(FocusTimerAction.Start);

        clock.Advance(2_500, deliverCallback: false);
        Assert.Equal(new FocusTimerSnapshot(1, FocusTimerStatus.Completed, 2, 0), timer.GetSnapshot());
        timer.Apply(FocusTimerAction.Start);
        clock.DeliverQueuedCallback();
        Assert.Equal(1, Assert.Single(completions).SessionId);
        Assert.Equal(new FocusTimerSnapshot(2, FocusTimerStatus.Running, 2, 2_000), timer.GetSnapshot());
        clock.Advance(2_000);
        Assert.Equal(new long[] { 1, 2 }, completions.Select(item => item.SessionId));
    }

    [Fact]
    public void InvalidDurationsLeaveStateUnchangedAndLongSessionsCanStart()
    {
        var clock = new FocusClock();
        using var timer = new FocusTimer(clock);
        var initial = timer.GetSnapshot();
        Assert.Throws<ArgumentOutOfRangeException>(() => timer.SetDuration(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => timer.SetDuration(-1));
        Assert.Equal(initial, timer.GetSnapshot());

        var configured = new FocusTimerSnapshot(0, FocusTimerStatus.Idle, int.MaxValue, int.MaxValue * 1_000L);
        Assert.Equal(configured, timer.SetDuration(int.MaxValue));
        timer.Apply(FocusTimerAction.Start);
        const long elapsed = uint.MaxValue - 1;
        clock.Advance(elapsed);
        Assert.Equal(configured with
        {
            SessionId = 1,
            Status = FocusTimerStatus.Running,
            RemainingMs = configured.RemainingMs - elapsed
        }, timer.GetSnapshot());
    }

    private sealed class FocusClock : TimeProvider
    {
        private long _timestamp;
        private Deadline? _timer;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _timer = new Deadline(this, () => callback(state));
            _timer.Change(dueTime, period);
            return _timer;
        }

        internal void Advance(long milliseconds, bool deliverCallback = true)
        {
            _timestamp += milliseconds * TimeSpan.TicksPerMillisecond;
            if (deliverCallback && _timer?.DueAt <= _timestamp)
            {
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                DeliverQueuedCallback();
            }
        }

        internal void DeliverQueuedCallback() => _timer!.Fire();

        private sealed class Deadline(FocusClock clock, Action fire) : ITimer
        {
            internal long? DueAt { get; private set; }

            internal void Fire() => fire();

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock._timestamp + dueTime.Ticks;
                return true;
            }

            public void Dispose() => DueAt = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
