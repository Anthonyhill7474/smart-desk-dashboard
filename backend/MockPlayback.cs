namespace SmartDeskDashboard.Api;

internal sealed class MockPlayback(TimeProvider clock, params PlaybackTrack[] tracks) : IPlaybackProvider
{
    private readonly object _gate = new();
    private readonly PlaybackTrack[] _tracks = tracks.ToArray();
    private int _trackIndex;
    private long _progressMs;
    private long? _startedAt;
    private int _volume = 50;

    internal static MockPlayback CreateDefault(TimeProvider clock) => new(clock,
        new PlaybackTrack("Window Signal", "Copper Meridian", "Quiet Orbit", PlaybackEndpoints.ArtworkPath, 184_000,
            LyricsFixtureId: "window-signal"),
        new PlaybackTrack("Paper Antenna", "Marble Current", "Late Reflections", null, 212_000));

    public ValueTask<PlaybackResult<PlaybackSnapshot>> GetSnapshotAsync(CancellationToken token) =>
        ValueTask.FromResult(new PlaybackResult<PlaybackSnapshot>(GetSnapshot()));

    public ValueTask<PlaybackResult<PlaybackSnapshot>> ExecuteAsync(PlaybackCommand command, CancellationToken token) =>
        ValueTask.FromResult(new PlaybackResult<PlaybackSnapshot>(command.Action switch
        {
            PlaybackAction.Play => Play(),
            PlaybackAction.Pause => Pause(),
            PlaybackAction.Next => Next(),
            PlaybackAction.Previous => Previous(),
            PlaybackAction.SetVolume => SetVolume(command.Volume),
            PlaybackAction.AdjustVolume => AdjustVolume(command.Volume),
            PlaybackAction.Toggle => Toggle(),
            _ => null
        }, PlaybackFailure.Unsupported));

    internal PlaybackSnapshot GetSnapshot()
    {
        lock (_gate)
            return SnapshotAt(clock.GetTimestamp());
    }

    internal PlaybackSnapshot Play() => SetPlaying(true);

    internal PlaybackSnapshot Pause() => SetPlaying(false);

    internal PlaybackSnapshot Toggle() => SetPlaying(null);

    private PlaybackSnapshot SetPlaying(bool? playing)
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            var progress = ProgressAt(now);
            if (!(playing ?? (_startedAt is null)))
            {
                _progressMs = progress;
                _startedAt = null;
            }
            else if (_tracks.Length > 0 && _startedAt is null)
            {
                _progressMs = progress == _tracks[_trackIndex].DurationMs ? 0 : progress;
                _startedAt = now;
            }

            return SnapshotAt(now);
        }
    }

    internal PlaybackSnapshot Next() => Move(1);

    internal PlaybackSnapshot Previous() => Move(-1);

    internal PlaybackSnapshot? SetVolume(int? volume)
    {
        if (volume is not (>= 0 and <= 100))
            return null;

        lock (_gate)
            return UpdateVolume(volume.Value);
    }

    internal PlaybackSnapshot AdjustVolume(int offset)
    {
        lock (_gate)
            return UpdateVolume((int)Math.Clamp((long)_volume + offset, 0, 100));
    }

    private PlaybackSnapshot UpdateVolume(int volume)
    {
        _volume = volume;
        return SnapshotAt(clock.GetTimestamp());
    }

    private PlaybackSnapshot Move(int step)
    {
        lock (_gate)
        {
            var now = clock.GetTimestamp();
            if (_tracks.Length > 0)
            {
                // Resolve a track that has ended before preserving its play/pause state.
                ProgressAt(now);
                _trackIndex = (_trackIndex + step + _tracks.Length) % _tracks.Length;
                _progressMs = 0;
                if (_startedAt is not null)
                    _startedAt = now;
            }

            return SnapshotAt(now);
        }
    }

    private PlaybackSnapshot SnapshotAt(long now)
    {
        var track = _tracks.Length > 0 ? _tracks[_trackIndex] : null;
        return new PlaybackSnapshot(track, ProgressAt(now), _startedAt is not null, _volume,
            track is null ? null : "Demo Desk Speaker");
    }

    private long ProgressAt(long now)
    {
        if (_startedAt is not long start)
            return _progressMs;

        var duration = _tracks[_trackIndex].DurationMs;
        var elapsed = clock.GetElapsedTime(start, now).Ticks / TimeSpan.TicksPerMillisecond;
        var progress = _progressMs + Math.Clamp(elapsed, 0, duration - _progressMs);
        if (progress == duration)
        {
            _progressMs = duration;
            _startedAt = null;
        }

        return progress;
    }
}
