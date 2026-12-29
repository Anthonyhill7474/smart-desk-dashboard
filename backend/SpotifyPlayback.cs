using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SmartDeskDashboard.Api;

internal sealed class SpotifyPlayback(SpotifyAuthorization authorization, HttpClient http, TimeProvider clock)
    : IPlaybackProvider, IDisposable
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan QuotaRetryDelay = TimeSpan.FromMinutes(1);
    private static readonly Uri Endpoint = new("https://api.spotify.com/v1/me/player");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
    private static readonly PlaybackSnapshot Idle = new(null, 0, false, null, null, IsReadOnly: true);

    private volatile CachedPlayback? cached;
    private DateTimeOffset retryAt;

    public ValueTask<PlaybackSnapshot?> GetSnapshotAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = cached;
        return ValueTask.FromResult(current?.Connection == authorization.Connection ? current?.Snapshot : null);
    }

    public ValueTask<PlaybackSnapshot?> ExecuteAsync(PlaybackCommand command, CancellationToken token) =>
        ValueTask.FromResult<PlaybackSnapshot?>(null);

    public void Dispose() => http.Dispose();

    // Only the hosted refresh loop calls this method. Reads never wait for Spotify.
    internal async Task<bool> RefreshAsync(CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();
        var connection = authorization.Connection;
        var snapshot = connection is not null && clock.GetUtcNow() >= retryAt
            ? await ReadAsync(connection, stoppingToken)
            : null;

        stoppingToken.ThrowIfCancellationRequested();
        var previous = cached;
        var next = snapshot is not null && connection == authorization.Connection
            ? new CachedPlayback(connection!, snapshot)
            : null;
        cached = next;
        return previous != next;
    }

    private async Task<PlaybackSnapshot?> ReadAsync(object connection, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken);
        var token = requestCancellation.Token;
        try
        {
            var accessToken = await authorization.GetAccessTokenAsync(token);
            if (accessToken is null || connection != authorization.Connection)
                return null;

            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, token);
            if (response.StatusCode == HttpStatusCode.NoContent)
                return Idle;

            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
            {
                var now = clock.GetUtcNow();
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date is { } date ? date - now : QuotaRetryDelay);
                delay = delay > RefreshInterval ? delay : RefreshInterval;
                retryAt = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            }

            if (response.StatusCode != HttpStatusCode.OK)
                return null;

            var state = await response.Content.ReadFromJsonAsync<PlayerState>(JsonOptions, token);
            return state is null ? null : MapSnapshot(state);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException or JsonException or IOException or FormatException)
        {
            stoppingToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static PlaybackSnapshot? MapSnapshot(PlayerState state)
    {
        var volume = state.Device?.VolumePercent is >= 0 and <= 100 ? state.Device.VolumePercent : null;
        var device = state.Device?.Name;
        if (state.Item is null || state.Item.Type is "episode")
            return Idle with { Volume = volume, Device = device };

        var item = state.Item;
        if (string.IsNullOrWhiteSpace(item.Name) || item.DurationMs <= 0)
            return null;

        var artists = string.Join(", ", (item.Artists ?? []).Select(artist => artist?.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name)));
        var trackUrl = item.Id is { Length: 22 } id && id.All(char.IsAsciiLetterOrDigit)
            ? "https://open.spotify.com/track/" + id
            : null;
        var artwork = trackUrl is null ? null : item.Album?.Images?.Select(image => image?.Url).FirstOrDefault(IsPermittedArtwork);
        var track = new PlaybackTrack(item.Name, artists, item.Album?.Name ?? "", artwork, item.DurationMs, trackUrl);
        return new(track, Math.Clamp(state.ProgressMs ?? 0, 0, item.DurationMs),
            state.IsPlaying, volume, device, IsReadOnly: true);
    }

    private static bool IsPermittedArtwork(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) &&
        value == url.AbsoluteUri &&
        url.Scheme == Uri.UriSchemeHttps && url.Host == "i.scdn.co" && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        url.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal) && url.AbsolutePath.Length > 7 &&
        url.AbsolutePath.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private sealed record CachedPlayback(object Connection, PlaybackSnapshot Snapshot);
    private sealed record PlayerState(PlayerItem? Item, PlayerDevice? Device, int? ProgressMs, bool IsPlaying);
    private sealed record PlayerItem(string? Id, string? Type, string? Name, int DurationMs, NamedItem?[]? Artists, Album? Album);
    private sealed record PlayerDevice(string? Name, int? VolumePercent);
    private sealed record NamedItem(string? Name);
    private sealed record Album(string? Name, Image?[]? Images);
    private sealed record Image(string? Url);
}

internal sealed class SpotifyPlaybackRefresh(
    SpotifyPlayback playback, DashboardState state, DashboardUpdates updates, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (await playback.RefreshAsync(stoppingToken))
            {
                state.MarkPlaybackChanged();
                updates.QueueState();
            }

            await Task.Delay(SpotifyPlayback.RefreshInterval, clock, stoppingToken);
        }
    }
}
