using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal sealed record PlaybackTrack(string Title, string Artist, string Album, string? ArtworkUrl, long DurationMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SpotifyUrl = null);

internal sealed record PlaybackSnapshot(PlaybackTrack? Track, long ProgressMs, bool IsPlaying, int? Volume, string? Device,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsReadOnly = false);

internal enum PlaybackAction { Play, Pause, Next, Previous, SetVolume, AdjustVolume, Toggle }

internal readonly record struct PlaybackCommand(PlaybackAction Action, int Volume = 0);

internal interface IPlaybackProvider
{
    // A null snapshot means the provider is unavailable. A device may omit its volume.
    ValueTask<PlaybackSnapshot?> GetSnapshotAsync(CancellationToken token);
    ValueTask<PlaybackSnapshot?> ExecuteAsync(PlaybackCommand command, CancellationToken token);
}

internal sealed class Playback(IPlaybackProvider provider, ILogger<Playback> logger)
{
    public ValueTask<PlaybackSnapshot?> GetSnapshotAsync(CancellationToken token) =>
        InvokeAsync(provider.GetSnapshotAsync, token);

    public ValueTask<PlaybackSnapshot?> ExecuteAsync(PlaybackCommand command, CancellationToken token) =>
        InvokeAsync(cancellation => provider.ExecuteAsync(command, cancellation), token);

    private async ValueTask<PlaybackSnapshot?> InvokeAsync(
        Func<CancellationToken, ValueTask<PlaybackSnapshot?>> operation, CancellationToken token)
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
            return null;
        }
    }
}

internal sealed class UnavailablePlaybackProvider : IPlaybackProvider
{
    public ValueTask<PlaybackSnapshot?> GetSnapshotAsync(CancellationToken token) => ValueTask.FromResult<PlaybackSnapshot?>(null);

    public ValueTask<PlaybackSnapshot?> ExecuteAsync(PlaybackCommand command, CancellationToken token) => GetSnapshotAsync(token);
}
