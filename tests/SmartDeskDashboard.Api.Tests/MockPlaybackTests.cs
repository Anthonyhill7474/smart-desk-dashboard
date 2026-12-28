using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class MockPlaybackTests
{
    [Fact]
    public void OnlyPlayingTimeCountsAndProgressStopsAtTheTrackEnd()
    {
        var clock = new PlaybackClock();
        var playback = MockPlayback.CreateDefault(clock);

        Assert.True(playback.Play().IsPlaying);
        clock.Advance(1_200);
        Assert.Equal(1_200, playback.Play().ProgressMs);
        clock.Advance(1_300);
        Assert.Equal(2_500, playback.Pause().ProgressMs);
        clock.Advance(75_000);
        Assert.Equal(2_500, playback.GetSnapshot().ProgressMs);
        Assert.Equal(2_500, playback.Play().ProgressMs);
        clock.Advance(500);
        Assert.Equal(3_000, playback.GetSnapshot().ProgressMs);

        clock.Advance(600_000);
        var ended = playback.GetSnapshot();
        Assert.False(ended.IsPlaying);
        Assert.Equal(Assert.IsType<PlaybackTrack>(ended.Track).DurationMs, ended.ProgressMs);
        Assert.Equal(ended, playback.GetSnapshot());
        Assert.Equal(0, playback.Play().ProgressMs);
        Assert.True(playback.GetSnapshot().IsPlaying);
    }

    [Fact]
    public void SkippingResetsProgressAndPreservesWhetherPlaybackIsRunning()
    {
        var clock = new PlaybackClock();
        var playback = MockPlayback.CreateDefault(clock);
        var first = playback.Play();
        clock.Advance(5_000);

        var next = playback.Next();
        Assert.True(next.IsPlaying);
        Assert.Equal(0, next.ProgressMs);
        Assert.Null(Assert.IsType<PlaybackTrack>(next.Track).ArtworkUrl);
        clock.Advance(500);
        Assert.Equal(500, playback.GetSnapshot().ProgressMs);

        playback.Pause();
        var previous = playback.Previous();
        Assert.False(previous.IsPlaying);
        Assert.Equal(first.Track, previous.Track);
        Assert.Equal(0, previous.ProgressMs);
        Assert.Equal(next.Track, playback.Previous().Track);
        Assert.Equal(first.Track, playback.Next().Track);
    }

    [Fact]
    public void EmptyTrackFixtureStaysIdleWhileVolumeCanStillBeSet()
    {
        var clock = new PlaybackClock();
        var playback = new MockPlayback(clock);
        var idle = new PlaybackSnapshot(null, 0, false, 50, null);

        Assert.Equal(idle, playback.GetSnapshot());
        Assert.Equal(idle, playback.Play());
        clock.Advance(300_000);
        Assert.Equal(idle, playback.Pause());
        Assert.Equal(idle, playback.Next());
        Assert.Equal(idle, playback.Previous());
        Assert.Equal(idle with { Volume = 0 }, playback.SetVolume(0));
        Assert.Null(playback.SetVolume(101));
        Assert.Equal(idle with { Volume = 0 }, playback.GetSnapshot());
    }

    private sealed class PlaybackClock : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        internal void Advance(int milliseconds) => _timestamp += milliseconds * TimeSpan.TicksPerMillisecond;
    }
}
