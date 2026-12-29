using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace SmartDeskDashboard.Api;

internal sealed class SpotifyAuthorization(
    IConfiguration configuration, SpotifyTokenClient tokenClient, TimeProvider clock,
    IOAuthTokenStore? tokenStore = null) : ISpotifyStatusSource, IDisposable
{
    internal const string Path = "/api/integrations/spotify";
    internal const string Origin = "http://127.0.0.1:5080";
    internal const string RedirectUri = Origin + Path + "/callback";
    internal const string Scopes = "user-read-playback-state user-modify-playback-state";
    internal static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(5);

    private readonly string? clientId = configuration["Integrations:Spotify:RedirectUri"] == RedirectUri
        ? configuration["Integrations:Spotify:ClientId"]?.Trim()
        : null;
    private readonly SemaphoreSlim lifecycle = new(1);
    private readonly IOAuthTokenStore store = tokenStore ?? new MemoryOAuthTokenStore();
    private readonly object stateLock = new();
    private PendingAuthorization? pending;
    private volatile Session? session;
    private volatile bool storeError;
    private bool restoreAttempted;
    private long generation;
    private DateTimeOffset retryAt;

    public bool IsConfigured => !string.IsNullOrEmpty(clientId);
    internal object? Connection => session?.Connection;

    public SpotifyConnectionState GetState()
    {
        if (storeError)
            return SpotifyConnectionState.Error;
        var current = session;
        if (current is null)
            return SpotifyConnectionState.Disconnected;

        return current.ExpiresAt > clock.GetUtcNow() ? SpotifyConnectionState.Available : SpotifyConnectionState.Stale;
    }

    public async Task<(string Location, string BrowserNonce)> BeginAsync(CancellationToken cancellationToken)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            var state = GenerateNonce();
            var browserNonce = GenerateNonce();
            var verifier = GenerateNonce();
            long version;
            lock (stateLock)
                version = generation;
            pending = new(state, browserNonce, verifier, clock.GetUtcNow() + AttemptLifetime, version);
            var location = QueryHelpers.AddQueryString("https://accounts.spotify.com/authorize",
                new Dictionary<string, string?>
                {
                    ["response_type"] = "code",
                    ["client_id"] = clientId,
                    ["redirect_uri"] = RedirectUri,
                    ["scope"] = Scopes,
                    ["state"] = state,
                    ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
                    ["code_challenge_method"] = "S256"
                });
            return (location, browserNonce);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task<bool> CompleteAsync(string state, string? browserNonce, string? code,
        CancellationToken cancellationToken)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (pending is not { } attempt || clock.GetUtcNow() >= attempt.ExpiresAt ||
                !Matches(state, attempt.State) || !Matches(browserNonce, attempt.BrowserNonce))
                return false;

            pending = null;
            if (code is null)
                return false;

            var version = attempt.Generation;
            lock (stateLock)
                if (version != generation)
                    return false;
            var result = await tokenClient.ExchangeAsync(clientId!, code, attempt.Verifier, cancellationToken);
            if (result.Token is not { } token || string.IsNullOrWhiteSpace(token.RefreshToken))
                return false;

            if (!await store.WriteAsync("spotify", clientId!, token.RefreshToken, cancellationToken))
            {
                storeError = true;
                return false;
            }
            restoreAttempted = true;
            retryAt = default;
            lock (stateLock)
            {
                if (version != generation)
                    return false;
                storeError = false;
                session = new Session(token.AccessToken!, token.RefreshToken, clock.GetUtcNow().AddSeconds(token.ExpiresIn));
                return true;
            }
        }
        finally
        {
            lifecycle.Release();
        }
    }

    // Backend consumers acquire a fresh token before a Spotify API call. Status reads never contact Spotify.
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await RestoreAsync(cancellationToken);
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            Session? current;
            long version;
            lock (stateLock)
            {
                current = session;
                version = generation;
            }
            if (current is null)
                return null;

            if (current.RequiresPersistence)
            {
                if (!await store.WriteAsync("spotify", clientId!, current.RefreshToken, cancellationToken))
                {
                    storeError = true;
                    return null;
                }
                lock (stateLock)
                {
                    if (version != generation)
                        return null;
                    current = new Session(current.AccessToken, current.RefreshToken, current.ExpiresAt, current.Connection);
                    session = current;
                    storeError = false;
                }
            }

            if (clock.GetUtcNow() < current.ExpiresAt)
                return current.AccessToken;

            if (clock.GetUtcNow() < retryAt)
                return null;
            var result = await tokenClient.RefreshAsync(clientId!, current.RefreshToken, cancellationToken);
            if (result.RateLimited)
            {
                var now = clock.GetUtcNow();
                var delay = result.RetryAfter?.Delta ??
                    (result.RetryAfter?.Date is { } date ? date - now : TimeSpan.FromMinutes(1));
                delay = delay < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay;
                retryAt = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
                return null;
            }
            if (result.InvalidGrant)
            {
                if (!await store.DeleteAsync("spotify", clientId!, cancellationToken))
                    storeError = true;
                lock (stateLock)
                    if (version == generation)
                        session = null;
                return null;
            }

            if (result.Token is not { } token)
                return null;

            var refresh = string.IsNullOrWhiteSpace(token.RefreshToken) ? current.RefreshToken : token.RefreshToken;
            if (refresh != current.RefreshToken && !await store.WriteAsync("spotify", clientId!, refresh, cancellationToken))
            {
                storeError = true;
                lock (stateLock)
                    if (version == generation)
                        session = new Session("", refresh, DateTimeOffset.MinValue, current.Connection, true);
                return null;
            }
            lock (stateLock)
            {
                if (version != generation)
                    return null;
                storeError = false;
                session = new Session(token.AccessToken!, refresh, clock.GetUtcNow().AddSeconds(token.ExpiresIn), current.Connection);
                return session.AccessToken;
            }
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task<bool> DisconnectAsync(CancellationToken cancellationToken)
    {
        lock (stateLock)
        {
            generation++;
            session = null;
        }
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            pending = null;
            lock (stateLock)
                session = null;
            restoreAttempted = true;
            retryAt = default;
            var deleted = IsConfigured && await store.DeleteAsync("spotify", clientId!, cancellationToken);
            storeError = !deleted;
            return deleted;
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured) return;
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (restoreAttempted) return;
            var version = Volatile.Read(ref generation);
            var credential = await store.ReadAsync("spotify", clientId!, cancellationToken);
            if (credential.Status is OAuthStoreStatus.Unavailable or OAuthStoreStatus.Corrupt ||
                credential.Status == OAuthStoreStatus.Found && string.IsNullOrWhiteSpace(credential.RefreshToken))
            {
                storeError = true;
                return;
            }
            restoreAttempted = true;
            lock (stateLock)
            {
                if (version != generation) return;
                storeError = false;
                if (credential is { Status: OAuthStoreStatus.Found, RefreshToken: { } refresh })
                    session = new Session("", refresh, DateTimeOffset.MinValue);
            }
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public void Dispose() => lifecycle.Dispose();

    private static string GenerateNonce() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private static bool Matches(string? candidate, string expected) =>
        candidate?.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), Encoding.ASCII.GetBytes(expected));

    private sealed class PendingAuthorization(string state, string browserNonce, string verifier,
        DateTimeOffset expiresAt, long generation)
    {
        public string State { get; } = state;
        public string BrowserNonce { get; } = browserNonce;
        public string Verifier { get; } = verifier;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public long Generation { get; } = generation;
    }

    private sealed class Session(string accessToken, string refreshToken, DateTimeOffset expiresAt,
        object? connection = null, bool requiresPersistence = false)
    {
        public object Connection { get; } = connection ?? new object();
        public string AccessToken { get; } = accessToken;
        public string RefreshToken { get; } = refreshToken;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool RequiresPersistence { get; } = requiresPersistence;
    }
}
