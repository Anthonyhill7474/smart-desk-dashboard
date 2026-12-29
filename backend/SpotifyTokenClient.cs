using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal sealed class SpotifyTokenClient(HttpClient http)
{
    internal static readonly Uri Endpoint = new("https://accounts.spotify.com/api/token");

    public Task<TokenResult> ExchangeAsync(string clientId, string code, string verifier,
        CancellationToken cancellationToken) => RequestAsync(new()
    {
        ["grant_type"] = "authorization_code",
        ["client_id"] = clientId,
        ["code"] = code,
        ["redirect_uri"] = SpotifyAuthorization.RedirectUri,
        ["code_verifier"] = verifier
    }, cancellationToken);

    public Task<TokenResult> RefreshAsync(string clientId, string refreshToken, CancellationToken cancellationToken) => RequestAsync(new()
    {
        ["grant_type"] = "refresh_token",
        ["client_id"] = clientId,
        ["refresh_token"] = refreshToken
    }, cancellationToken);

    private async Task<TokenResult> RequestAsync(Dictionary<string, string> form, CancellationToken cancellationToken = default)
    {
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await http.PostAsync(Endpoint, content, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return new(null, false, true, response.Headers.RetryAfter);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var error = await response.Content.ReadFromJsonAsync<OAuthError>(cancellationToken);
                return new(null, error?.Error == "invalid_grant");
            }

            if (!response.IsSuccessStatusCode)
                return default;

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            return token is { ExpiresIn: > 0 }
                && string.Equals(token.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(token.AccessToken)
                ? new(token, false)
                : default;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException or JsonException or IOException
                or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
    }

    internal readonly record struct TokenResult(TokenResponse? Token, bool InvalidGrant,
        bool RateLimited = false, RetryConditionHeaderValue? RetryAfter = null);

    internal sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("token_type")]
        public string? TokenType { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }
    }

    private sealed class OAuthError
    {
        public string? Error { get; init; }
    }
}
