using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public sealed class SpotifyAuthorizationTests
{
    private const string Root = "/api/integrations/spotify";
    private const string Origin = "http://127.0.0.1:5080";
    private const string Callback = Origin + Root + "/callback";
    private const string ClientId = "fixture-client-id";
    private const string Code = "fixture-authorization-code";
    private const string FirstAccess = "fixture-first-access";
    private const string FirstRefresh = "fixture-first-refresh";
    private const string RotatedRefresh = "fixture-rotated-refresh";
    private const string SecondAccess = "fixture-second-access";
    private const string PrivateError = "fixture-private-provider-error";

    [Fact]
    public async Task CallbackRequiresCurrentStateAndBrowserAndConsumesAttemptOnce()
    {
        await WithHost(async (client, fixture, clock, _, _, cancellation) =>
        {
            await AssertStatus(client, "disconnected", cancellation);
            using var wrongOrigin = await Post(client, "/connect", cancellation, "http://other.example");
            Assert.Equal(HttpStatusCode.Forbidden, wrongOrigin.StatusCode);
            using var wrongHost = new HttpRequestMessage(HttpMethod.Get, Root);
            wrongHost.Headers.Host = "other.example";
            using var wrongHostResponse = await client.SendAsync(wrongHost, cancellation);
            Assert.Equal(HttpStatusCode.NotFound, wrongHostResponse.StatusCode);

            var expired = await Begin(client, cancellation);
            clock.Advance(TimeSpan.FromMinutes(5));
            await RejectCallback(client, expired, Code, cancellation);

            var attempt = await Begin(client, cancellation);
            await RejectCallback(client, attempt with { State = "unknown-state" }, Code, cancellation);
            await RejectCallback(client, attempt with { Cookie = null }, Code, cancellation);
            await RejectCallback(client, attempt, Code + "&code=second-code", cancellation);
            await RejectCallback(client, attempt, Code + "&error=access_denied", cancellation);
            Assert.Empty(fixture.Requests);

            using var denied = await SendCallback(client, attempt, "error=access_denied", cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            await RejectCallback(client, attempt, Code, cancellation);
            Assert.Empty(fixture.Requests);

            attempt = await Begin(client, cancellation);
            fixture.Reply(HttpStatusCode.OK, Tokens(FirstAccess, FirstRefresh));
            using var completed = await SendCallback(client, attempt, "code=" + Code, cancellation);
            Assert.Equal(HttpStatusCode.SeeOther, completed.StatusCode);
            Assert.Equal(Root, completed.Headers.Location?.OriginalString);
            Assert.True(completed.Headers.CacheControl?.NoStore);
            Assert.Equal("no-referrer", Assert.Single(completed.Headers.GetValues("Referrer-Policy")));
            Assert.Empty(await completed.Content.ReadAsStringAsync(cancellation));
            var exchange = Assert.Single(fixture.Requests);
            Assert.Equal("authorization_code", exchange["grant_type"]);
            Assert.Equal(ClientId, exchange["client_id"]);
            Assert.Equal(Callback, exchange["redirect_uri"]);
            Assert.Equal(Code, exchange["code"]);
            Assert.False(exchange.ContainsKey("client_secret"));
            var verifier = Assert.IsType<string>(Assert.Single(exchange["code_verifier"]));
            Assert.NotEqual(attempt.State, verifier);
            Assert.Equal(attempt.Challenge,
                WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));

            await RejectCallback(client, attempt, Code, cancellation);
            Assert.Single(fixture.Requests);
            await AssertStatus(client, "available", cancellation);
        });
    }

    [Fact]
    public async Task ExpiryRefreshRotationRevocationAndReauthorizationKeepTokensInBackend()
    {
        await WithHost(async (client, fixture, clock, services, logs, cancellation) =>
        {
            var oauth = services.GetRequiredService<SpotifyAuthorization>();
            var attempt = await Begin(client, cancellation);
            fixture.Reply(HttpStatusCode.BadGateway, new { error = PrivateError });
            using var failure = await SendCallback(client, attempt, "code=" + Code, cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
            Assert.DoesNotContain(PrivateError, await failure.Content.ReadAsStringAsync(cancellation));
            await AssertStatus(client, "disconnected", cancellation);

            await Authorize(client, fixture, cancellation);
            Assert.Equal(FirstAccess, await oauth.GetAccessTokenAsync(cancellation));
            clock.Advance(TimeSpan.FromSeconds(60));
            await AssertStatus(client, "stale", cancellation);
            Assert.Equal(2, fixture.Requests.Count);

            fixture.Reply(HttpStatusCode.TooManyRequests, new { error = PrivateError });
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            await AssertStatus(client, "stale", cancellation);
            fixture.Reply(HttpStatusCode.OK, Tokens(SecondAccess, RotatedRefresh));
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            Assert.Equal(3, fixture.Requests.Count);
            clock.Advance(TimeSpan.FromMinutes(1));
            var access = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => oauth.GetAccessTokenAsync(cancellation)));
            Assert.All(access, result => Assert.Equal(SecondAccess, result));
            Assert.Equal(4, fixture.Requests.Count);
            Assert.Equal("refresh_token", fixture.Requests.Last()["grant_type"]);
            Assert.Equal(FirstRefresh, fixture.Requests.Last()["refresh_token"]);

            clock.Advance(TimeSpan.FromSeconds(60));
            fixture.Reply(HttpStatusCode.OK, Tokens(SecondAccess, null));
            Assert.Equal(SecondAccess, await oauth.GetAccessTokenAsync(cancellation));
            Assert.Equal(RotatedRefresh, fixture.Requests.Last()["refresh_token"]);

            clock.Advance(TimeSpan.FromSeconds(60));
            fixture.Reply(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = PrivateError });
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            Assert.Equal(RotatedRefresh, fixture.Requests.Last()["refresh_token"]);
            await AssertStatus(client, "disconnected", cancellation);
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            Assert.Equal(6, fixture.Requests.Count);

            await Authorize(client, fixture, cancellation);
            await AssertStatus(client, "available", cancellation);
            var pending = await Begin(client, cancellation);
            using var disconnected = await Post(client, "/disconnect", cancellation);
            Assert.Equal(HttpStatusCode.SeeOther, disconnected.StatusCode);
            await AssertStatus(client, "disconnected", cancellation);
            await RejectCallback(client, pending, Code, cancellation);
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            Assert.Equal(7, fixture.Requests.Count);

            var verifier = Assert.IsType<string>(Assert.Single(fixture.Requests[1]["code_verifier"]));
            using var page = await client.GetAsync(Root + "?returnUrl=https://example.test", cancellation);
            page.EnsureSuccessStatusCode();
            var html = await page.Content.ReadAsStringAsync(cancellation);
            Assert.Contains("""href="/">Back to dashboard""", html);
            Assert.Contains("SSH", html);
            Assert.DoesNotContain("example.test", html);
            foreach (var value in new[] { ClientId, Code, FirstAccess, FirstRefresh, SecondAccess, RotatedRefresh,
                PrivateError, verifier, attempt.State })
            {
                Assert.DoesNotContain(value, html);
                Assert.DoesNotContain(logs.Messages, message => message.Contains(value, StringComparison.Ordinal));
            }
        });
    }

    [Theory]
    [InlineData(null, Callback, ClientId)]
    [InlineData("Spotify", "http://localhost:5080/api/integrations/spotify/callback", ClientId)]
    [InlineData("Spotify", Callback, "")]
    public async Task MissingConfigurationLeavesHostAndMockPlaybackAvailable(
        string? provider, string redirect, string clientId)
    {
        await WithHost(async (client, fixture, _, _, logs, cancellation) =>
        {
            await AssertStatus(client, "disconnected", cancellation, provider is null ? "disabled" : "not-configured");
            using var connect = await Post(client, "/connect", cancellation);
            Assert.Equal(HttpStatusCode.NotFound, connect.StatusCode);
            using var callback = await client.GetAsync($"{Root}/callback?code={Code}", cancellation);
            Assert.Equal(HttpStatusCode.NotFound, callback.StatusCode);
            Assert.DoesNotContain(Code, await callback.Content.ReadAsStringAsync(cancellation));
            Assert.DoesNotContain(logs.Messages, message => message.Contains(Code, StringComparison.Ordinal));
            Assert.Empty(fixture.Requests);

            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", cancellation);
            Assert.Equal("healthy", health.GetProperty("status").GetString());
            using var playback = await client.GetAsync("/api/playback", cancellation);
            playback.EnsureSuccessStatusCode();
            Assert.Contains("Quiet Orbit", await playback.Content.ReadAsStringAsync(cancellation));
        }, provider, redirect, clientId);
    }

    [Fact]
    public async Task RefreshHonorsProviderRetryAfter()
    {
        await WithHost(async (client, fixture, clock, services, _, cancellation) =>
        {
            var oauth = services.GetRequiredService<SpotifyAuthorization>();
            await Authorize(client, fixture, cancellation);
            clock.Advance(TimeSpan.FromSeconds(60));
            fixture.Reply(HttpStatusCode.TooManyRequests, new { error = "rate_limited" }, retrySeconds: 20);
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            fixture.Reply(HttpStatusCode.OK, Tokens(SecondAccess, null));
            clock.Advance(TimeSpan.FromSeconds(19));
            Assert.Null(await oauth.GetAccessTokenAsync(cancellation));
            Assert.Equal(2, fixture.Requests.Count);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(SecondAccess, await oauth.GetAccessTokenAsync(cancellation));
        });
    }

    private static async Task Authorize(HttpClient client, OAuthFixture fixture, CancellationToken cancellation)
    {
        var attempt = await Begin(client, cancellation);
        fixture.Reply(HttpStatusCode.OK, Tokens(FirstAccess, FirstRefresh));
        using var response = await SendCallback(client, attempt, "code=" + Code, cancellation);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
    }

    private static async Task<Attempt> Begin(HttpClient client, CancellationToken cancellation)
    {
        using var response = await Post(client, "/connect", cancellation);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync(cancellation));
        var location = Assert.IsType<Uri>(response.Headers.Location);
        Assert.Equal("https://accounts.spotify.com/authorize", location.GetLeftPart(UriPartial.Path));
        var fields = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("code", fields["response_type"]);
        Assert.Equal("S256", fields["code_challenge_method"]);
        Assert.Equal(ClientId, fields["client_id"]);
        Assert.Equal(Callback, fields["redirect_uri"]);
        Assert.Equal("user-read-playback-state user-modify-playback-state", fields["scope"]);
        Assert.False(fields.ContainsKey("code_verifier"));
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        return new(Assert.Single(fields["state"])!, Assert.Single(fields["code_challenge"])!, cookie.Split(';')[0]);
    }

    private static async Task RejectCallback(HttpClient client, Attempt attempt, string code, CancellationToken cancellation)
    {
        using var response = await SendCallback(client, attempt, "code=" + code, cancellation);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(Code, await response.Content.ReadAsStringAsync(cancellation));
    }

    private static async Task<HttpResponseMessage> SendCallback(HttpClient client, Attempt attempt, string fields,
        CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Root}/callback?state={attempt.State}&{fields}");
        if (attempt.Cookie is not null)
            request.Headers.Add("Cookie", attempt.Cookie);
        return await client.SendAsync(request, cancellation);
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, CancellationToken cancellation,
        string origin = Origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Root + path);
        request.Headers.Add("Origin", origin);
        return await client.SendAsync(request, cancellation);
    }

    private static async Task AssertStatus(HttpClient client, string expected, CancellationToken cancellation,
        string mode = "configured")
    {
        using var response = await client.GetAsync("/api/settings/integrations", cancellation);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellation);
        var fields = Assert.IsType<JsonDocument>(body).RootElement;
        Assert.Equal(4, fields.EnumerateObject().Count());
        Assert.Equal(expected, fields.GetProperty("spotify").GetString());
        Assert.Equal(mode, fields.GetProperty("spotifyAuthorization").GetString());
        Assert.False(fields.GetProperty("spotifyPlaybackSelected").GetBoolean());
        Assert.False(fields.GetProperty("spotifyLoopbackAvailable").GetBoolean());
    }

    private static object Tokens(string access, string? refresh) =>
        new { access_token = access, refresh_token = refresh, expires_in = 60, token_type = "Bearer" };

    private static async Task WithHost(
        Func<HttpClient, OAuthFixture, FixtureClock, IServiceProvider, CaptureLogs, CancellationToken, Task> verify,
        string? provider = "Spotify", string redirect = Callback, string clientId = ClientId)
    {
        using var fixture = new OAuthFixture();
        var clock = new FixtureClock();
        var logs = new CaptureLogs();
        List<string> args = ["--environment", "Production", "--urls", "http://127.0.0.1:0",
            "--Integrations:OAuth:Storage", "Memory",
            "--Integrations:Spotify:RedirectUri", redirect, "--Integrations:Spotify:ClientId", clientId];
        if (provider is not null)
            args.AddRange(["--Integrations:Spotify:Provider", provider]);

        await using var app = Program.BuildApplication(args.ToArray(), configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddHttpClient<SpotifyTokenClient>().ConfigurePrimaryHttpMessageHandler(() => fixture);
            services.AddLogging(logging => logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            client.DefaultRequestHeaders.Host = "127.0.0.1:5080";
            await verify(client, fixture, clock, app.Services, logs, timeout.Token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed record Attempt(string State, string Challenge, string? Cookie);

    private sealed class FixtureClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }

    private sealed class OAuthFixture : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, object Body, int? RetrySeconds)> replies = new();
        public List<Dictionary<string, StringValues>> Requests { get; } = [];
        public void Reply(HttpStatusCode status, object body, int? retrySeconds = null) =>
            replies.Enqueue((status, body, retrySeconds));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(new Uri("https://accounts.spotify.com/api/token"), request.RequestUri);
            Requests.Add(QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken)));
            var (status, body, retrySeconds) = replies.Dequeue();
            var response = new HttpResponseMessage(status) { Content = JsonContent.Create(body) };
            if (retrySeconds is { } seconds)
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            return response;
        }
    }

    private sealed class CaptureLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Sink(Messages);
        public void Dispose() { }

        private sealed class Sink(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception) + exception);
        }
    }
}
