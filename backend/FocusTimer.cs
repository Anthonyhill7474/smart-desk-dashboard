using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

[JsonConverter(typeof(JsonStringEnumConverter<FocusTimerStatus>))]
internal enum FocusTimerStatus
{
    Idle,
    Running,
    Paused,
    Completed
}

internal enum FocusTimerAction
{
    Start,
    Pause,
    Resume,
    Reset,
    Toggle
}

internal sealed record FocusTimerSnapshot(
    long SessionId, FocusTimerStatus Status, int DurationSeconds, long RemainingMs);

internal sealed class FocusTimer : IDisposable
{
    internal const int DefaultDurationSeconds = 25 * 60;

    // System timers have a finite maximum due time. Wake and rearm for longer sessions.
    private static readonly TimeSpan MaxDueTime = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private readonly ITimer _deadline;
    private int _durationSeconds = DefaultDurationSeconds;
    private TimeSpan _remaining = TimeSpan.FromSeconds(DefaultDurationSeconds);
    private FocusTimerStatus _status = FocusTimerStatus.Idle;
    private long _sessionId;
    private long _startedAt;
    private bool _disposed;

    internal FocusTimer(TimeProvider clock)
    {
        _clock = clock;
        _deadline = clock.CreateTimer(_ => OnDeadline(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal event Action<FocusTimerSnapshot>? SessionCompleted;
    internal event Action? StatusChanged;

    internal FocusTimerSnapshot GetSnapshot() => Update().Snapshot;

    internal FocusTimerSnapshot Apply(FocusTimerAction action) => Update(action).Snapshot;

    internal void AdjustDuration(int offset) => Update(durationOffset: offset);

    // A valid duration can only be applied when no unfinished session exists.
    internal FocusTimerSnapshot? SetDuration(int durationSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationSeconds);
        var (snapshot, applied) = Update(durationSeconds: durationSeconds);
        return applied ? snapshot : null;
    }

    private (FocusTimerSnapshot Snapshot, bool Applied) Update(
        FocusTimerAction? action = null, int? durationSeconds = null, int? durationOffset = null)
    {
        FocusTimerSnapshot? completion;
        FocusTimerSnapshot snapshot;
        bool statusChanged;
        var applied = true;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var previousStatus = _status;
            var now = _clock.GetTimestamp();
            completion = CompleteIfDue(now);
            if (durationOffset is int offset)
            {
                var adjusted = (int)Math.Clamp((long)_durationSeconds + offset, 1, int.MaxValue);
                if (adjusted != _durationSeconds)
                    durationSeconds = adjusted;
            }
            if (durationSeconds is int duration)
            {
                applied = _status is FocusTimerStatus.Idle or FocusTimerStatus.Completed;
                if (applied)
                {
                    _durationSeconds = duration;
                    Reset();
                }
            }

            if (action == FocusTimerAction.Toggle)
            {
                action = _status switch
                {
                    FocusTimerStatus.Running => FocusTimerAction.Pause,
                    FocusTimerStatus.Paused => FocusTimerAction.Resume,
                    _ => FocusTimerAction.Start
                };
            }

            switch (action)
            {
                case FocusTimerAction.Start when _status is FocusTimerStatus.Idle or FocusTimerStatus.Completed:
                    _sessionId++;
                    _remaining = TimeSpan.FromSeconds(_durationSeconds);
                    RunFrom(now);
                    break;
                case FocusTimerAction.Pause when _status == FocusTimerStatus.Running:
                    _remaining = RemainingAt(now);
                    _status = FocusTimerStatus.Paused;
                    StopDeadline();
                    break;
                case FocusTimerAction.Resume when _status == FocusTimerStatus.Paused:
                    RunFrom(now);
                    break;
                case FocusTimerAction.Reset:
                    Reset();
                    break;
            }

            snapshot = SnapshotAt(now);
            statusChanged = snapshot.Status != previousStatus;
        }

        if (statusChanged)
            StatusChanged?.Invoke();
        PublishCompletion(completion);
        return (snapshot, applied);
    }

    private void OnDeadline()
    {
        FocusTimerSnapshot? completion;
        lock (_gate)
        {
            if (_disposed || _status != FocusTimerStatus.Running)
                return;

            var now = _clock.GetTimestamp();
            completion = CompleteIfDue(now);
            if (completion is null)
                ArmDeadline(RemainingAt(now));
        }

        if (completion is not null)
            StatusChanged?.Invoke();
        PublishCompletion(completion);
    }

    private FocusTimerSnapshot? CompleteIfDue(long now)
    {
        if (_status != FocusTimerStatus.Running || RemainingAt(now) > TimeSpan.Zero)
            return null;

        _status = FocusTimerStatus.Completed;
        _remaining = TimeSpan.Zero;
        StopDeadline();
        return SnapshotAt(now);
    }

    private void PublishCompletion(FocusTimerSnapshot? completion)
    {
        if (completion is not null)
            SessionCompleted?.Invoke(completion);
    }

    private void RunFrom(long now)
    {
        _startedAt = now;
        _status = FocusTimerStatus.Running;
        ArmDeadline(_remaining);
    }

    private void Reset()
    {
        _remaining = TimeSpan.FromSeconds(_durationSeconds);
        _status = FocusTimerStatus.Idle;
        StopDeadline();
    }

    private void ArmDeadline(TimeSpan remaining) =>
        _deadline.Change(TimeSpan.FromMilliseconds(Math.Ceiling(
            Math.Min(remaining.TotalMilliseconds, MaxDueTime.TotalMilliseconds))), Timeout.InfiniteTimeSpan);

    private void StopDeadline() => _deadline.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    private TimeSpan RemainingAt(long now)
    {
        if (_status != FocusTimerStatus.Running)
            return _remaining;

        var elapsed = _clock.GetElapsedTime(_startedAt, now);
        return _remaining - TimeSpan.FromTicks(Math.Clamp(elapsed.Ticks, 0, _remaining.Ticks));
    }

    private FocusTimerSnapshot SnapshotAt(long now) =>
        new(_sessionId, _status, _durationSeconds, (long)Math.Ceiling(RemainingAt(now).TotalMilliseconds));

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _deadline.Dispose();
        }
    }
}
