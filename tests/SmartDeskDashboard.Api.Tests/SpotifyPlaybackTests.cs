using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SmartDeskDashboard.Api.Hardware;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public sealed class SpotifyPlaybackTests
{
    private const string TrackResponse = """
        {"progress_ms":4512,"is_playing":true,
         "device":{"id":"fixture-device-id","name":"Fixture speaker","volume_percent":58,"supports_volume":true},
         "item":{"id":"FixtureTrack0000000001","type":"track","name":"Fixture track","duration_ms":150000,
          "artists":[{"name":"First artist"},{"name":"Second artist"}],
          "album":{"name":"Fixture album","images":[{"url":"https://i.scdn.co/image/abc123"}]}}}
        """;

    private const string DevicesResponse = """
        {"devices":[
            {"id":"fixture-device-id","name":"Fixture speaker","is_active":true,"supports_volume":true},
            {"id":"other-device","name":"Fixture headphones"},
            {"id":"restricted-device","name":"Fixture restricted","is_restricted":true},
            {"id":null,"name":"Fixture unaddressable"}]}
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
            4512, true, 58, "Fixture speaker", IsSpotify: true, CanChangeVolume: true), snapshot);

        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        Assert.False(await fixture.Refresh());
        Assert.Equal(2, fixture.PlayerRequests);

        fixture.Reply(HttpStatusCode.NoContent);
        Assert.True(await fixture.Refresh());
        Assert.Equal(new PlaybackSnapshot(null, 0, false, null, null, IsReadOnly: true, IsSpotify: true), await fixture.Read());
        fixture.Reply(HttpStatusCode.OK, """{"item":null,"device":{"name":"Idle speaker"},"progress_ms":-123}""");
        Assert.True(await fixture.Refresh());
        Assert.Equal(new PlaybackSnapshot(null, 0, false, null, "Idle speaker", IsSpotify: true), await fixture.Read());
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
    [InlineData("play", "PUT", "play?device_id=fixture-device-id")]
    [InlineData("pause", "PUT", "pause?device_id=fixture-device-id")]
    [InlineData("previous", "POST", "previous?device_id=fixture-device-id")]
    [InlineData("next", "POST", "next?device_id=fixture-device-id")]
    [InlineData("toggle", "PUT", "pause?device_id=fixture-device-id")]
    [InlineData("setVolume", "PUT", "volume?volume_percent=47&device_id=fixture-device-id")]
    [InlineData("adjustVolume", "PUT", "volume?volume_percent=100&device_id=fixture-device-id")]
    public async Task CommandsSendOneMutationAndCacheTheRefreshedPlayer(string action, string method, string suffix)
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        await fixture.Refresh();

        fixture.Expect(new HttpMethod(method), "/" + suffix, HttpStatusCode.NoContent);
        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("Fixture track", "Refreshed fixture"));
        var command = new PlaybackCommand(Enum.Parse<PlaybackAction>(action, ignoreCase: true), Volume: 47);
        var result = await fixture.Playback.ExecuteAsync(command, CancellationToken.None);

        Assert.Equal("Refreshed fixture", result.Value?.Track?.Title);
        Assert.Equal(result.Value, await fixture.Read());
        Assert.Equal(3, fixture.PlayerRequests);
    }

    [Fact]
    public async Task ListsDevicesAndOnlyTransfersToAFreshSelectableTarget()
    {
        using var fixture = new Fixture();
        Assert.Equal(PlaybackFailure.Disconnected, (await fixture.Playback.GetDevicesAsync(CancellationToken.None)).Failure);
        await fixture.Authorize();
        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        var devices = (await fixture.Playback.GetDevicesAsync(CancellationToken.None)).Value;
        Assert.Collection(devices!,
            device => Assert.Equal(new("fixture-device-id", "Fixture speaker", true, true), device),
            device => Assert.Equal(new("other-device", "Fixture headphones", false, true), device),
            device => Assert.Equal(new("restricted-device", "Fixture restricted", false, false), device),
            device => Assert.Equal(new(null, "Fixture unaddressable", false, false), device));

        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        Assert.Equal(PlaybackFailure.DeviceUnavailable, (await Select("missing-device")).Failure);
        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        Assert.Equal(PlaybackFailure.Unsupported, (await Select("restricted-device")).Failure);
        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        fixture.Expect(HttpMethod.Put, "", HttpStatusCode.NoContent,
            requestBody: """{"device_ids":["other-device"],"play":false}""");
        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("Fixture speaker", "Fixture headphones"));
        Assert.Equal("Fixture headphones", (await Select("other-device")).Value?.Device);
        Assert.Equal("Fixture headphones", (await fixture.Read())?.Device);
        Assert.Equal(6, fixture.PlayerRequests);

        ValueTask<PlaybackResult<PlaybackSnapshot>> Select(string id) =>
            fixture.Playback.ExecuteAsync(new(PlaybackAction.SelectDevice, DeviceId: id), CancellationToken.None);
    }

    [Fact]
    public async Task BlocksUnsupportedVolumeAndTransportWithoutAnActiveDevice()
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("supports_volume\":true", "supports_volume\":false"));
        await fixture.Refresh();
        Assert.False((await fixture.Read())!.CanChangeVolume);
        Assert.Equal(PlaybackFailure.Unsupported, (await fixture.Playback.ExecuteAsync(
            new(PlaybackAction.SetVolume, 70), CancellationToken.None)).Failure);

        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("supports_volume\":true", "is_restricted\":true"));
        await fixture.Refresh();
        Assert.True((await fixture.Read())!.IsReadOnly);
        Assert.Equal(PlaybackFailure.Unsupported, (await fixture.Playback.ExecuteAsync(
            new(PlaybackAction.Next), CancellationToken.None)).Failure);

        fixture.Reply(HttpStatusCode.NoContent);
        await fixture.Refresh();
        Assert.Equal(PlaybackFailure.DeviceUnavailable, (await fixture.Playback.ExecuteAsync(
            new(PlaybackAction.Play), CancellationToken.None)).Failure);
        Assert.Equal(3, fixture.PlayerRequests);
    }

    [Fact]
    public async Task FailedAndTimedOutSkipIsNeverReplayedAndReadsRecover()
    {
        using var fixture = new Fixture();
        await fixture.Authorize();
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        await fixture.Refresh();
        fixture.Expect(HttpMethod.Post, "/next?device_id=fixture-device-id", HttpStatusCode.InternalServerError);
        Assert.Equal(PlaybackFailure.Unavailable, (await Next()).Failure);

        fixture.Clock.RunShortTimers = true;
        fixture.ExpectTimeout(HttpMethod.Post, "/next?device_id=fixture-device-id");
        Assert.Equal(PlaybackFailure.TimedOut, (await Next()).Failure);
        fixture.Clock.RunShortTimers = false;
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        await fixture.Refresh();
        Assert.Equal("Fixture track", (await fixture.Read())?.Track?.Title);

        fixture.Expect(HttpMethod.Post, "/next?device_id=fixture-device-id", HttpStatusCode.TooManyRequests, retryAfter: 20);
        Assert.Equal(PlaybackFailure.RateLimited, (await Next()).Failure);
        Assert.Equal(PlaybackFailure.RateLimited, (await Next()).Failure);
        Assert.Equal(PlaybackFailure.RateLimited, (await fixture.Playback.GetDevicesAsync(CancellationToken.None)).Failure);
        Assert.Equal(5, fixture.PlayerRequests);
        fixture.Clock.Now += TimeSpan.FromSeconds(20);
        fixture.Reply(HttpStatusCode.OK, TrackResponse);
        await fixture.Refresh();
        Assert.Equal(6, fixture.PlayerRequests);

        ValueTask<PlaybackResult<PlaybackSnapshot>> Next() =>
            fixture.Playback.ExecuteAsync(new(PlaybackAction.Next), CancellationToken.None);
    }

    [Theory]
    [InlineData("Spotify", "Spotify", typeof(SpotifyPlayback))]
    [InlineData("Spotify", null, typeof(UnavailablePlaybackProvider))]
    [InlineData(null, "Spotify", typeof(MockPlayback))]
    [InlineData("Mock", null, typeof(MockPlayback))]
    public async Task SelectionRequiresExplicitPlaybackAndAuthorizationConfiguration(
        string? playback, string? authorization, Type providerType)
    {
        var args = new List<string> { "--environment", "Production", "--Integrations:OAuth:Storage", "Memory",
            "--Integrations:Spotify:ClientId", "", "--Integrations:Spotify:RedirectUri", "" };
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
            Assert.Equal(PlaybackFailure.Disconnected, (await spotify.GetSnapshotAsync(CancellationToken.None)).Failure);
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
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--Playback:Provider", "Spotify",
                "--Integrations:Spotify:Provider", "Spotify", "--Integrations:OAuth:Storage", "Memory",
                "--urls", "http://127.0.0.1:0"],
            configureServices: services =>
            {
                services.AddSingleton(fixture.Playback);
                services.AddSingleton(fixture.Authorization);
                fixture.Clock.PausePolling = true;
                services.AddSingleton<TimeProvider>(fixture.Clock);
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
        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/playback/next");
        crossOrigin.Headers.Add("Origin", "https://fixture.example");
        using var refused = await client.SendAsync(crossOrigin, token);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(1, fixture.PlayerRequests);

        var revision = (await client.GetFromJsonAsync<DashboardSnapshot>("/api/dashboard/state", token))!.PlaybackRevision;
        fixture.Expect(HttpMethod.Post, "/next?device_id=fixture-device-id", HttpStatusCode.NoContent);
        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("Fixture track", "Fixture next"));
        using var next = await client.PostAsync("/api/playback/next", null, token);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal("Fixture next", (await next.Content.ReadFromJsonAsync<PlaybackSnapshot>(token))?.Track?.Title);
        Assert.Equal("Fixture next", (await client.GetFromJsonAsync<PlaybackSnapshot>("/api/playback", token))?.Track?.Title);
        Assert.True((await client.GetFromJsonAsync<DashboardSnapshot>("/api/dashboard/state", token))!.PlaybackRevision > revision);

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input =>
        {
            if (input is ButtonEvent { Button: ButtonId.Button5, Edge: InputEdge.Pressed })
                finished.TrySetResult();
        };
        fixture.Expect(HttpMethod.Post, "/next?device_id=fixture-device-id", HttpStatusCode.NoContent);
        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("Fixture track", "Fixture simulated next"));
        using var simulated = await client.PostAsJsonAsync("/api/simulator/buttons", new { button = 5, edge = "Pressed" }, token);
        Assert.Equal(HttpStatusCode.NoContent, simulated.StatusCode);
        await finished.Task.WaitAsync(token);
        Assert.Equal("Fixture simulated next", (await client.GetFromJsonAsync<PlaybackSnapshot>("/api/playback", token))?.Track?.Title);

        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        using var deviceList = await client.GetAsync("/api/playback/devices", token);
        Assert.True(deviceList.Headers.CacheControl?.NoStore);
        Assert.Contains((await deviceList.Content.ReadFromJsonAsync<PlaybackDevice[]>(token))!,
            device => device.Id == "other-device" && device.IsSelectable);
        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        using var missing = await client.PutAsJsonAsync("/api/playback/device", new { deviceId = "missing" }, token);
        await AssertProblem(missing, HttpStatusCode.Conflict, "device-unavailable", token);
        fixture.Expect(HttpMethod.Get, "/devices", HttpStatusCode.OK, DevicesResponse);
        fixture.Expect(HttpMethod.Put, "", HttpStatusCode.NoContent,
            requestBody: """{"device_ids":["other-device"],"play":false}""");
        fixture.Reply(HttpStatusCode.OK, TrackResponse.Replace("Fixture speaker", "Fixture headphones"));
        using var transferred = await client.PutAsJsonAsync("/api/playback/device", new { deviceId = "other-device" }, token);
        Assert.Equal(HttpStatusCode.OK, transferred.StatusCode);
        Assert.Equal("Fixture headphones", (await transferred.Content.ReadFromJsonAsync<PlaybackSnapshot>(token))?.Device);

        fixture.Expect(HttpMethod.Post, "/next?device_id=fixture-device-id", HttpStatusCode.Forbidden, "fixture-private-error");
        using var forbidden = await client.PostAsync("/api/playback/next", null, token);
        await AssertProblem(forbidden, HttpStatusCode.UnprocessableEntity, "unsupported", token);
        fixture.Expect(HttpMethod.Post, "/next?device_id=fixture-device-id", HttpStatusCode.TooManyRequests, "fixture-private-error");
        using var limited = await client.PostAsync("/api/playback/next", null, token);
        await AssertProblem(limited, HttpStatusCode.TooManyRequests, "rate-limited", token);
        using var limitedRead = await client.GetAsync("/api/playback", token);
        await AssertProblem(limitedRead, HttpStatusCode.TooManyRequests, "rate-limited", token);
        await fixture.Authorization.DisconnectAsync(token);
        using var disconnected = await client.GetAsync("/api/playback", token);
        await AssertProblem(disconnected, HttpStatusCode.ServiceUnavailable, "disconnected", token);
        await app.StopAsync(token);
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code, CancellationToken token)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal("urn:smartdesk:playback:" + code, body.GetProperty("type").GetString());
        Assert.DoesNotContain("fixture-private-error", body.GetRawText());
    }

    private sealed class Fixture : IDisposable
    {
        public FixtureClock Clock { get; } = new();
        public SpotifyAuthorization Authorization { get; }
        public SpotifyPlayback Playback { get; }
        public int PlayerRequests { get; private set; }
        private readonly ConcurrentQueue<ExpectedRequest> responses = new();
        public Func<CancellationToken, Task<HttpResponseMessage>> NextResponse
        {
            set => responses.Enqueue(new(HttpMethod.Get, "", null, value));
        }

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
            var playerHttp = new HttpClient(new FixtureHandler(async (request, token) =>
            {
                PlayerRequests++;
                Assert.True(responses.TryDequeue(out var expected), "Unexpected Spotify player request");
                Assert.Equal(expected.Method, request.Method);
                Assert.Equal("https://api.spotify.com/v1/me/player" + expected.Suffix, request.RequestUri?.AbsoluteUri);
                Assert.Equal(new AuthenticationHeaderValue("Bearer", "fixture-player-access"), request.Headers.Authorization);
                if (expected.Body is not null)
                    Assert.Equal(expected.Body, await request.Content!.ReadAsStringAsync(token));
                return await expected.Respond(token);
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

        public void Reply(HttpStatusCode status, string? body = null, int? retryAfter = null) =>
            Expect(HttpMethod.Get, "", status, body, retryAfter: retryAfter);

        public void Expect(HttpMethod method, string suffix, HttpStatusCode status, string? body = null,
            string? requestBody = null, int? retryAfter = null)
        {
            responses.Enqueue(new(method, suffix, requestBody, _ =>
            {
                var response = new HttpResponseMessage(status);
                if (body is not null)
                    response.Content = new StringContent(body);
                if (retryAfter is { } seconds)
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
                return Task.FromResult(response);
            }));
        }

        public void ExpectTimeout(HttpMethod method, string suffix) =>
            responses.Enqueue(new(method, suffix, null, async token =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException();
            }));

        public Task<bool> Refresh() => Playback.RefreshAsync(CancellationToken.None);
        public async Task<PlaybackSnapshot?> Read() => (await Playback.GetSnapshotAsync(CancellationToken.None)).Value;

        private sealed record ExpectedRequest(HttpMethod Method, string Suffix, string? Body,
            Func<CancellationToken, Task<HttpResponseMessage>> Respond);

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
        public bool PausePolling { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state,
                RunShortTimers ? TimeSpan.FromMilliseconds(100) :
                PausePolling && dueTime == SpotifyPlayback.RefreshInterval ? Timeout.InfiniteTimeSpan : dueTime, period);
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
