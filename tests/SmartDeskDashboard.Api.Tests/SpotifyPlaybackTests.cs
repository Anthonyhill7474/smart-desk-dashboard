using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public sealed class SpotifyPlaybackTests
{
    private const string TrackResponse = """
        {"progress_ms":4512,"is_playing":true,
         "device":{"id":"fixture-device-id","name":"Fixture speaker","volume_percent":58},
         "item":{"id":"FixtureTrack0000000001","type":"track","name":"Fixture track","duration_ms":150000,
          "artists":[{"name":"First artist"},{"name":"Second artist"}],
          "album":{"name":"Fixture album","images":[{"url":"https://i.scdn.co/image/abc123"}]}}}
        """;

    [Fact]
    public async Task MapsPlayerFieldsAndPublishesOnlyChangesIncludingIdle()
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.True(await fixture.Refresh());
        var snapshot = await fixture.Read();
        Assert.Equal(new PlaybackSnapshot(
            new PlaybackTrack("Fixture track", "First artist, Second artist", "Fixture album",
                "https://i.scdn.co/image/abc123", 150_000, "https://open.spotify.com/track/FixtureTrack0000000001"),
            4512, true, 58, "Fixture speaker", IsReadOnly: true), snapshot);

        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.False(await fixture.Refresh());
        Assert.Null(await fixture.Playback.ExecuteAsync(new(PlaybackAction.Play), CancellationToken.None));
        Assert.Equal(2, fixture.PlayerRequests);

        fixture.Reply(HttpStatusCode.NoContent);
        Assert.True(await fixture.Refresh());
        Assert.Equal(new PlaybackSnapshot(null, 0, false, null, null, IsReadOnly: true), await fixture.Read());
        fixture.Reply(HttpStatusCode.OK, """{"item":null,"device":{"name":"Idle speaker"},"progress_ms":-123}""");
        Assert.True(await fixture.Refresh());
        Assert.Equal(new PlaybackSnapshot(null, 0, false, null, "Idle speaker", IsReadOnly: true), await fixture.Read());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://i.scdn.co/image/abc123")]
    [InlineData("https://i.scdn.co.example/image/abc123")]
    [InlineData("https://i.scdn.co/image/abc123?key=fixture-private")]
    [InlineData("https://i.scdn.co/anything/abc123")]
    public async Task MissingOrUnpermittedArtworkLeavesTrackAvailable(string? url)
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        var body = url is null
            ? TrackResponse.Replace(""","images":[{"url":"https://i.scdn.co/image/abc123"}]""", "")
            : TrackResponse.Replace("https://i.scdn.co/image/abc123", url);
        fixture.Reply(HttpStatusCode.OK, body);
        Assert.True(await fixture.Refresh());
        var track = Assert.IsType<PlaybackTrack>((await fixture.Read())?.Track);
        Assert.Equal("Fixture track", track.Title);
        Assert.Null(track.ArtworkUrl);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 27, 27)]
    [InlineData(HttpStatusCode.TooManyRequests, 0, 5)]
    [InlineData(HttpStatusCode.Forbidden, null, 60)]
    public async Task QuotaFailuresClearSnapshotAndDelayProviderReads(HttpStatusCode status, int? retryAfter, int delay)
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.True(await fixture.Refresh());
        fixture.Reply(status, """{"error":{"message":"fixture-private-error"}}""", retryAfter);
        Assert.True(await fixture.Refresh());
        Assert.Null(await fixture.Read());

        fixture.Clock.Now += TimeSpan.FromSeconds(delay - 1);
        Assert.False(await fixture.Refresh());
        Assert.Equal(2, fixture.PlayerRequests);
        fixture.Clock.Now += TimeSpan.FromSeconds(1);
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.True(await fixture.Refresh());
        Assert.Equal(3, fixture.PlayerRequests);
    }

    [Fact]
    public async Task TimeoutClearsSnapshotAndHostCancellationPropagates()
    {
        using var fixture = new Fixture();
        Assert.False(await fixture.Refresh());
        Assert.Equal(0, fixture.PlayerRequests);
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.True(await fixture.Refresh());

        fixture.NextResponse = async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        };
        fixture.Clock.RunShortTimers = true;
        Assert.True(await fixture.Refresh());
        Assert.Null(await fixture.Read());

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Clock.RunShortTimers = false;
        fixture.NextResponse = async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        };
        using var shutdown = new CancellationTokenSource();
        var refresh = fixture.Playback.RefreshAsync(shutdown.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await refresh);
    }

    [Fact]
    public async Task DisconnectHidesCachedTrackAndDiscardsInFlightResult()
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.True(await fixture.Refresh());

        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.NextResponse = token => response.Task.WaitAsync(token);
        var refresh = fixture.Refresh();
        Assert.Equal(2, fixture.PlayerRequests);

        await fixture.Authorization.DisconnectAsync(CancellationToken.None);
        Assert.Null(await fixture.Read());
        await fixture.Authorize();
        Assert.Null(await fixture.Read());
        response.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(TrackResponse) });
        Assert.True(await refresh);
        Assert.Null(await fixture.Read());
    }

    [Theory]
    [InlineData("Spotify", "Spotify", typeof(SpotifyPlayback))]
    [InlineData("Spotify", null, typeof(UnavailablePlaybackProvider))]
    [InlineData(null, "Spotify", typeof(MockPlayback))]
    [InlineData("Mock", null, typeof(MockPlayback))]
    public async Task SelectionRequiresExplicitPlaybackAndAuthorizationConfiguration(
        string? playback, string? authorization, Type providerType)
    {
        var args = new List<string> { "--environment", "Production" };
        if (playback is not null)
            args.AddRange(["--Playback:Provider", playback]);
        if (authorization is not null)
            args.AddRange(["--Integrations:Spotify:Provider", authorization]);
        await using var app = Program.BuildApplication(args.ToArray());
        var provider = app.Services.GetRequiredService<IPlaybackProvider>();
        Assert.IsType(providerType, provider);
        if (provider is SpotifyPlayback spotify)
        {
            Assert.Same(spotify, app.Services.GetRequiredService<SpotifyPlayback>());
            Assert.False(await spotify.RefreshAsync(CancellationToken.None));
            Assert.Null(await spotify.GetSnapshotAsync(CancellationToken.None));
        }
    }

    [Fact]
    public async Task HostedRefreshPublishesRevisionAndLeavesOtherEndpointsResponsive()
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.NextResponse = async requestToken =>
        {
            started.SetResult();
            return await reply.Task.WaitAsync(requestToken);
        };
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--Playback:Provider", "Spotify", "--Integrations:Spotify:Provider", "Spotify",
                "--urls", "http://127.0.0.1:0"],
            configureServices: services =>
            {
                services.AddSingleton(fixture.Playback);
                services.AddSingleton(fixture.Authorization);
            });

        await app.StartAsync(token);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        await started.Task.WaitAsync(token);
        using var unavailable = await client.GetAsync("/api/playback", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        using var health = await client.GetAsync("/api/health", token);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var navigation = await client.PutAsJsonAsync("/api/navigation", new { pageId = "spotify" }, token);
        Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(TrackResponse) });

        while ((await client.GetFromJsonAsync<DashboardSnapshot>("/api/dashboard/state", token))?.PlaybackRevision == 0)
            await Task.Delay(20, token);

        using var playback = await client.GetAsync("/api/playback", token);
        Assert.True(playback.Headers.CacheControl?.NoStore);
        var snapshot = await playback.Content.ReadFromJsonAsync<PlaybackSnapshot>(token);
        Assert.Equal("Fixture track", snapshot?.Track?.Title);
        using var play = await client.PostAsync("/api/playback/play", null, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, play.StatusCode);
        Assert.Equal(1, fixture.PlayerRequests);
        await app.StopAsync(token);
    }

    private sealed class Fixture : IDisposable
    {
        public FixtureClock Clock { get; } = new();
        public SpotifyAuthorization Authorization { get; }
        public SpotifyPlayback Playback { get; }
        public int PlayerRequests { get; private set; }
        public Func<CancellationToken, Task<HttpResponseMessage>>? NextResponse { get; set; }

        public Fixture()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Integrations:Spotify:ClientId"] = "fixture-client",
                ["Integrations:Spotify:RedirectUri"] = SpotifyAuthorization.RedirectUri
            }).Build();

            tokenHttp = new HttpClient(new FixtureHandler((request, _) =>
            {
                Assert.Equal(SpotifyTokenClient.Endpoint, request.RequestUri);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        access_token = "fixture-player-access", refresh_token = "fixture-player-refresh",
                        token_type = "Bearer", expires_in = 3600
                    })
                });
            }));
            Authorization = new SpotifyAuthorization(configuration, new SpotifyTokenClient(tokenHttp), Clock);
            var playerHttp = new HttpClient(new FixtureHandler((request, token) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("https://api.spotify.com/v1/me/player", request.RequestUri?.AbsoluteUri);
                Assert.Equal(new AuthenticationHeaderValue("Bearer", "fixture-player-access"), request.Headers.Authorization);
                PlayerRequests++;
                var respond = NextResponse;
                NextResponse = null;
                return Assert.IsAssignableFrom<Func<CancellationToken, Task<HttpResponseMessage>>>(respond)(token);
            }));
            Playback = new SpotifyPlayback(Authorization, playerHttp, Clock);
        }

        private readonly HttpClient tokenHttp;

        public async Task Authorize()
        {
            var attempt = await Authorization.BeginAsync(CancellationToken.None);
            var state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(attempt.Location).Query)["state"];
            Assert.True(await Authorization.CompleteAsync(state.ToString(), attempt.BrowserNonce,
                "fixture-authorization-code", CancellationToken.None));
        }

        public void Reply(HttpStatusCode status, string? body = null, int? retryAfter = null)
        {
            NextResponse = _ =>
            {
                var response = new HttpResponseMessage(status);
                if (body is not null)
                    response.Content = new StringContent(body);
                if (retryAfter is { } seconds)
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
                return Task.FromResult(response);
            };
        }

        public Task<bool> Refresh() => Playback.RefreshAsync(CancellationToken.None);
        public ValueTask<PlaybackSnapshot?> Read() => Playback.GetSnapshotAsync(CancellationToken.None);

        public void Dispose()
        {
            Playback.Dispose();
            Authorization.Dispose();
            tokenHttp.Dispose();
        }
    }

    private sealed class FixtureClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public bool RunShortTimers { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, RunShortTimers ? TimeSpan.FromMilliseconds(100) : dueTime, period);
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
