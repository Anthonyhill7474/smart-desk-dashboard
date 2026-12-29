using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace SmartDeskDashboard.Api;

internal sealed class SpotifyAuthorization(
    IConfiguration configuration, SpotifyTokenClient tokenClient, TimeProvider clock) : ISpotifyStatusSource, IDisposable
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
    private PendingAuthorization? pending;
    private volatile Session? session;

    public bool IsConfigured => !string.IsNullOrEmpty(clientId);
    internal object? Connection => session?.Connection;

    public SpotifyConnectionState GetState()
    {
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
            pending = new(state, browserNonce, verifier, clock.GetUtcNow() + AttemptLifetime);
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

            var result = await tokenClient.ExchangeAsync(clientId!, code, attempt.Verifier);
            if (result.Token is not { } token || string.IsNullOrWhiteSpace(token.RefreshToken))
                return false;

            session = new Session(token.AccessToken!, token.RefreshToken, clock.GetUtcNow().AddSeconds(token.ExpiresIn));
            return true;
        }
        finally
        {
            lifecycle.Release();
        }
    }

    // Backend consumers acquire a fresh token before a Spotify API call. Status reads never contact Spotify.
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (session is not { } current)
                return null;

            if (clock.GetUtcNow() < current.ExpiresAt)
                return current.AccessToken;

            var result = await tokenClient.RefreshAsync(clientId!, current.RefreshToken, cancellationToken);
            if (result.InvalidGrant)
                session = null;

            if (result.Token is not { } token)
                return null;

            session = new Session(token.AccessToken!,
                string.IsNullOrWhiteSpace(token.RefreshToken) ? current.RefreshToken : token.RefreshToken,
                clock.GetUtcNow().AddSeconds(token.ExpiresIn), current.Connection);
            return session.AccessToken;
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            pending = null;
            session = null;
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

    private sealed class PendingAuthorization(string state, string browserNonce, string verifier, DateTimeOffset expiresAt)
    {
        public string State { get; } = state;
        public string BrowserNonce { get; } = browserNonce;
        public string Verifier { get; } = verifier;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
    }

    private sealed class Session(string accessToken, string refreshToken, DateTimeOffset expiresAt, object? connection = null)
    {
        public object Connection { get; } = connection ?? new object();
        public string AccessToken { get; } = accessToken;
        public string RefreshToken { get; } = refreshToken;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
    }
}
