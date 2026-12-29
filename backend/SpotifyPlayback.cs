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
    private const string Endpoint = "https://api.spotify.com/v1/me/player";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
    private static readonly PlaybackSnapshot Idle = new(null, 0, false, null, null, IsReadOnly: true, IsSpotify: true);

    private readonly SemaphoreSlim requests = new(1);
    private volatile CachedPlayback? cached;
    private DateTimeOffset retryAt;
    private PlaybackFailure retryFailure;

    internal event Action? Changed;

    public ValueTask<PlaybackResult<PlaybackSnapshot>> GetSnapshotAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = authorization.Connection;
        var current = cached;
        return ValueTask.FromResult(connection is null ? new PlaybackResult<PlaybackSnapshot>(null, PlaybackFailure.Disconnected)
            : current?.Connection == connection ? current.Result : new(null));
    }

    public ValueTask<PlaybackResult<PlaybackDevice[]>> GetDevicesAsync(CancellationToken token) =>
        RunAsync(ReadDevicesAsync, token);

    public ValueTask<PlaybackResult<PlaybackSnapshot>> ExecuteAsync(PlaybackCommand command, CancellationToken token) =>
        RunAsync((access, cancellation) => ExecuteCommandAsync(command, access, cancellation), token);

    public void Dispose()
    {
        http.Dispose();
        requests.Dispose();
    }

    internal async Task<bool> RefreshAsync(CancellationToken stoppingToken)
    {
        var previous = cached;
        await RunAsync(ReadAndCacheAsync, stoppingToken, refresh: true);
        return previous != cached;
    }

    private async ValueTask<PlaybackResult<T>> RunAsync<T>(
        Func<Access, CancellationToken, Task<PlaybackResult<T>>> operation, CancellationToken caller, bool refresh = false)
        where T : class
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, caller);
        var token = deadline.Token;
        try
        {
            await authorization.RestoreAsync(token);
            var connection = authorization.Connection;
            await requests.WaitAsync(token);
            try
            {
                var result = await TryProviderAsync(async () =>
                {
                    if (connection is null || connection != authorization.Connection)
                        return new PlaybackResult<T>(null, PlaybackFailure.Disconnected);
                    if (clock.GetUtcNow() < retryAt)
                        return new(null, retryFailure);

                    var accessToken = await authorization.GetAccessTokenAsync(token);
                    if (connection != authorization.Connection)
                        return new(null, PlaybackFailure.Disconnected);
                    if (accessToken is null)
                        return new(null);

                    var result = await operation(new Access(connection, accessToken), token);
                    return connection == authorization.Connection ? result : new(null, PlaybackFailure.Disconnected);
                });
                caller.ThrowIfCancellationRequested();
                if (result.Value is null && (refresh || result.Failure is PlaybackFailure.RateLimited or PlaybackFailure.Disconnected))
                {
                    // Discard data for a connection that ended during the request.
                    if (connection == authorization.Connection && connection is not null)
                        Cache(new(connection, new(null, result.Failure), null));
                    else if (cached?.Connection == connection || authorization.Connection is null)
                        Cache(null);
                }
                return result;
            }
            finally
            {
                requests.Release();
            }
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested)
        {
            return new(null, PlaybackFailure.TimedOut);
        }
    }

    private async Task<PlaybackResult<PlaybackSnapshot>> ExecuteCommandAsync(
        PlaybackCommand command, Access access, CancellationToken token)
    {
        var current = cached?.Connection == access.Connection ? cached : null;
        if (command.Action == PlaybackAction.SelectDevice)
        {
            var devices = await ReadDevicesAsync(access, token);
            if (devices.Value is null)
                return new(null, devices.Failure);

            var target = Array.Find(devices.Value, device => device.Id == command.DeviceId && device.Id is not null);
            if (target is null)
                return new(null, PlaybackFailure.DeviceUnavailable);
            if (!target.IsSelectable)
                return new(null, PlaybackFailure.Unsupported);

            using var transfer = new HttpRequestMessage(HttpMethod.Put, Endpoint);
            transfer.Content = JsonContent.Create(new { device_ids = new[] { target.Id }, play = false });
            return await SendCommandAsync(transfer, access, token);
        }

        if (current?.Result.Value is not { } snapshot || current.Device is not { } activeDevice)
            return new(null, PlaybackFailure.DeviceUnavailable);
        if (snapshot.IsReadOnly)
            return new(null, PlaybackFailure.Unsupported);

        var action = command.Action == PlaybackAction.Toggle
            ? snapshot.IsPlaying ? PlaybackAction.Pause : PlaybackAction.Play
            : command.Action;
        var (method, path) = action switch
        {
            PlaybackAction.Play => (HttpMethod.Put, "play"),
            PlaybackAction.Pause => (HttpMethod.Put, "pause"),
            PlaybackAction.Next => (HttpMethod.Post, "next"),
            PlaybackAction.Previous => (HttpMethod.Post, "previous"),
            PlaybackAction.SetVolume or PlaybackAction.AdjustVolume => (HttpMethod.Put, "volume"),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        var url = Endpoint + "/" + path;
        if (path == "volume")
        {
            if (!snapshot.CanChangeVolume || (action == PlaybackAction.AdjustVolume && snapshot.Volume is null))
                return new(null, PlaybackFailure.Unsupported);

            var volume = action == PlaybackAction.SetVolume
                ? command.Volume
                : (int)Math.Clamp((long)snapshot.Volume!.Value + command.Volume, 0, 100);
            if (volume is < 0 or > 100)
                return new(null, PlaybackFailure.Unsupported);
            url += "?volume_percent=" + volume;
        }
        if (DeviceId(activeDevice) is { } id)
            url += (path == "volume" ? "&" : "?") + "device_id=" + Uri.EscapeDataString(id);

        using var request = new HttpRequestMessage(method, url);
        return await SendCommandAsync(request, access, token);
    }

    private async Task<PlaybackResult<PlaybackSnapshot>> SendCommandAsync(
        HttpRequestMessage request, Access access, CancellationToken token)
    {
        if (access.Connection != authorization.Connection)
            return new(null, PlaybackFailure.Disconnected);

        // Each user command sends one mutation. The follow-up request only reads the player.
        using var response = await SendAsync(request, access, token);
        if (!response.IsSuccessStatusCode)
            return new(null, ClassifyFailure(response));

        return await ReadAndCacheAsync(access, token);
    }

    private async Task<PlaybackResult<PlaybackDevice[]>> ReadDevicesAsync(Access access, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + "/devices");
        using var response = await SendAsync(request, access, token);
        if (response.StatusCode != HttpStatusCode.OK)
            return new(null, ClassifyFailure(response));

        var list = await response.Content.ReadFromJsonAsync<DeviceList>(JsonOptions, token);
        if (list?.Devices is null)
            return new(null);

        return new(list.Devices.OfType<PlayerDevice>().Select(device =>
        {
            var id = DeviceId(device);
            return new PlaybackDevice(id, string.IsNullOrWhiteSpace(device.Name) ? "Unnamed device" : device.Name,
                device.IsActive, id is not null && !device.IsRestricted);
        }).ToArray());
    }

    private async Task<PlaybackResult<PlaybackSnapshot>> ReadAndCacheAsync(Access access, CancellationToken token)
    {
        PlayerDevice? device = null;
        var result = await TryProviderAsync<PlaybackSnapshot>(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            using var response = await SendAsync(request, access, token);
            if (response.StatusCode == HttpStatusCode.NoContent)
                return new(Idle);
            if (response.StatusCode != HttpStatusCode.OK)
                return new(null, ClassifyFailure(response, playerRead: true));

            var state = await response.Content.ReadFromJsonAsync<PlayerState>(JsonOptions, token);
            var snapshot = state is null ? null : MapSnapshot(state);
            device = snapshot is null ? null : state?.Device;
            return new(snapshot);
        });
        if (access.Connection == authorization.Connection)
            Cache(new(access.Connection, result, device));
        return result;
    }

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Access access, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return http.SendAsync(request, token);
    }

    private PlaybackFailure ClassifyFailure(HttpResponseMessage response, bool playerRead = false)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests ||
            (response.StatusCode == HttpStatusCode.Forbidden && (playerRead || response.Headers.RetryAfter is not null)))
        {
            var now = clock.GetUtcNow();
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date is { } date ? date - now : QuotaRetryDelay);
            delay = delay > RefreshInterval ? delay : RefreshInterval;
            retryAt = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            retryFailure = response.StatusCode == HttpStatusCode.TooManyRequests || retry is not null
                ? PlaybackFailure.RateLimited : PlaybackFailure.Unavailable;
            return retryFailure;
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => PlaybackFailure.Disconnected,
            HttpStatusCode.Forbidden => PlaybackFailure.Unsupported,
            HttpStatusCode.NotFound when !playerRead => PlaybackFailure.DeviceUnavailable,
            _ => PlaybackFailure.Unavailable
        };
    }

    private static async Task<PlaybackResult<T>> TryProviderAsync<T>(Func<Task<PlaybackResult<T>>> operation)
        where T : class
    {
        try
        {
            return await operation();
        }
        catch (OperationCanceledException)
        {
            return new(null, PlaybackFailure.TimedOut);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException or FormatException)
        {
            return new(null);
        }
    }

    private void Cache(CachedPlayback? next)
    {
        var previous = cached;
        cached = next;
        if (previous?.Connection != next?.Connection || previous?.Result != next?.Result)
            Changed?.Invoke();
    }

    private static string? DeviceId(PlayerDevice device) =>
        device.Id is { Length: <= 256 } id && !string.IsNullOrWhiteSpace(id) ? id : null;

    private static PlaybackSnapshot? MapSnapshot(PlayerState state)
    {
        var volume = state.Device?.VolumePercent is >= 0 and <= 100 ? state.Device.VolumePercent : null;
        var device = state.Device?.Name;
        var readOnly = state.Device is null || state.Device.IsRestricted;
        var canChangeVolume = !readOnly && state.Device?.SupportsVolume == true;
        if (state.Item is null || state.Item.Type is "episode")
            return Idle with
            {
                Volume = volume, Device = device, IsPlaying = state.IsPlaying,
                IsReadOnly = readOnly, CanChangeVolume = canChangeVolume
            };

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
            state.IsPlaying, volume, device, IsReadOnly: readOnly, IsSpotify: true, CanChangeVolume: canChangeVolume);
    }

    private static bool IsPermittedArtwork(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) &&
        value == url.AbsoluteUri &&
        url.Scheme == Uri.UriSchemeHttps && url.Host == "i.scdn.co" && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        url.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal) && url.AbsolutePath.Length > 7 &&
        url.AbsolutePath.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private sealed record Access(object Connection, string Token);
    private sealed record CachedPlayback(object Connection, PlaybackResult<PlaybackSnapshot> Result, PlayerDevice? Device);
    private sealed record PlayerState(PlayerItem? Item, PlayerDevice? Device, int? ProgressMs, bool IsPlaying);
    private sealed record PlayerItem(string? Id, string? Type, string? Name, int DurationMs, NamedItem?[]? Artists, Album? Album);
    private sealed record PlayerDevice(string? Id, string? Name, int? VolumePercent, bool IsActive, bool IsRestricted, bool SupportsVolume);
    private sealed record DeviceList(PlayerDevice?[]? Devices);
    private sealed record NamedItem(string? Name);
    private sealed record Album(string? Name, Image?[]? Images);
    private sealed record Image(string? Url);
}

internal sealed class SpotifyPlaybackRefresh(
    SpotifyPlayback playback, DashboardState state, DashboardUpdates updates, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        playback.Changed += PublishChange;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await playback.RefreshAsync(stoppingToken);
                await Task.Delay(SpotifyPlayback.RefreshInterval, clock, stoppingToken);
            }
        }
        finally
        {
            playback.Changed -= PublishChange;
        }
    }

    private void PublishChange()
    {
        state.MarkPlaybackChanged();
        updates.QueueState();
    }
}
