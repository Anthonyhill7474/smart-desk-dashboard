using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal sealed record PlaybackTrack(string Title, string Artist, string Album, string? ArtworkUrl, long DurationMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SpotifyUrl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LyricsFixtureId = null);

internal sealed record PlaybackSnapshot(PlaybackTrack? Track, long ProgressMs, bool IsPlaying, int? Volume, string? Device,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsReadOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSpotify = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanChangeVolume = false);

internal sealed record PlaybackDevice(string? Id, string Name, bool IsActive, bool IsSelectable);

internal enum PlaybackAction { Play, Pause, Next, Previous, SetVolume, AdjustVolume, Toggle, SelectDevice }

internal readonly record struct PlaybackCommand(PlaybackAction Action, int Volume = 0, string? DeviceId = null);

internal enum PlaybackFailure { Unavailable, Disconnected, RateLimited, Unsupported, DeviceUnavailable, TimedOut }

internal readonly record struct PlaybackResult<T>(T? Value, PlaybackFailure Failure = PlaybackFailure.Unavailable)
    where T : class;

internal interface IPlaybackProvider
{
    ValueTask<PlaybackResult<PlaybackSnapshot>> GetSnapshotAsync(CancellationToken token);
    ValueTask<PlaybackResult<PlaybackSnapshot>> ExecuteAsync(PlaybackCommand command, CancellationToken token);
    ValueTask<PlaybackResult<PlaybackDevice[]>> GetDevicesAsync(CancellationToken token) =>
        ValueTask.FromResult(new PlaybackResult<PlaybackDevice[]>(null, PlaybackFailure.Unsupported));
}

internal sealed class Playback(IPlaybackProvider provider, ILogger<Playback> logger)
{
    public ValueTask<PlaybackResult<PlaybackSnapshot>> GetSnapshotAsync(CancellationToken token) =>
        InvokeAsync(provider.GetSnapshotAsync, token);

    public ValueTask<PlaybackResult<PlaybackDevice[]>> GetDevicesAsync(CancellationToken token) =>
        InvokeAsync(provider.GetDevicesAsync, token);

    public ValueTask<PlaybackResult<PlaybackSnapshot>> ExecuteAsync(PlaybackCommand command, CancellationToken token) =>
        InvokeAsync(cancellation => provider.ExecuteAsync(command, cancellation), token);

    private async ValueTask<PlaybackResult<T>> InvokeAsync<T>(
        Func<CancellationToken, ValueTask<PlaybackResult<T>>> operation, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await operation(token);
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            // Provider exceptions can contain private request or response details.
            logger.LogWarning("Playback provider request failed.");
            return new(null);
        }
    }
}

internal sealed class UnavailablePlaybackProvider(PlaybackFailure failure = PlaybackFailure.Unavailable) : IPlaybackProvider
{
    public ValueTask<PlaybackResult<PlaybackSnapshot>> GetSnapshotAsync(CancellationToken token) =>
        ValueTask.FromResult(new PlaybackResult<PlaybackSnapshot>(null, failure));

    public ValueTask<PlaybackResult<PlaybackSnapshot>> ExecuteAsync(PlaybackCommand command, CancellationToken token) =>
        GetSnapshotAsync(token);

    public ValueTask<PlaybackResult<PlaybackDevice[]>> GetDevicesAsync(CancellationToken token) =>
        ValueTask.FromResult(new PlaybackResult<PlaybackDevice[]>(null, failure));
}
