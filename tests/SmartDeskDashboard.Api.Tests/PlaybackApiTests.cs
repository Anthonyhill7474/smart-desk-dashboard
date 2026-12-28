using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class PlaybackApiTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task LocalPlaybackApiServesFixturesAndAppliesPlaybackActions(string environment)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);

        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            await VerifyPlaybackApi(client, timeout.Token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    internal static async Task VerifyPlaybackApi(HttpClient client, CancellationToken cancellationToken)
    {
        const string path = "/api/playback";
        using var initialResponse = await client.GetAsync(path, cancellationToken);
        Assert.True(initialResponse.Headers.CacheControl?.NoStore);
        var initial = await ReadSnapshot(initialResponse);
        var first = Assert.IsType<MockTrack>(initial.Track);
        Assert.Equal("Window Signal", first.Title);
        Assert.Equal("Copper Meridian", first.Artist);
        Assert.Equal("Quiet Orbit", first.Album);
        Assert.Equal(184_000, first.DurationMs);
        Assert.Equal("Demo Desk Speaker", initial.Device);
        Assert.False(initial.IsPlaying);
        Assert.Equal(0, initial.ProgressMs);
        Assert.Equal(50, initial.Volume);

        var artworkUrl = Assert.IsType<string>(first.ArtworkUrl);
        Assert.StartsWith(path + "/artwork/", artworkUrl);
        using var artwork = await client.GetAsync(artworkUrl, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, artwork.StatusCode);
        Assert.Equal("image/png", artwork.Content.Headers.ContentType?.MediaType);
        var image = await artwork.Content.ReadAsByteArrayAsync(cancellationToken);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, image[..8]);

        Assert.True((await Act("play")).IsPlaying);
        var next = await Act("next");
        Assert.True(next.IsPlaying);
        Assert.Equal("Paper Antenna", Assert.IsType<MockTrack>(next.Track).Title);
        Assert.Null(next.Track.ArtworkUrl);
        var paused = await Act("pause");
        Assert.Equal(next.Track, paused.Track);
        Assert.False(paused.IsPlaying);
        using var pausedResponse = await client.GetAsync(path, cancellationToken);
        Assert.Equal(paused, await ReadSnapshot(pausedResponse));
        var previous = await Act("previous");
        Assert.Equal(first, previous.Track);
        Assert.False(previous.IsPlaying);
        Assert.Equal(0, previous.ProgressMs);

        foreach (var volume in new[] { 0, 100 })
        {
            using var response = await client.PutAsJsonAsync(path + "/volume", new { volume }, cancellationToken);
            Assert.Equal(volume, (await ReadSnapshot(response)).Volume);
        }

        foreach (var json in new[] { """{"volume":-1}""", """{"volume":101}""", """{"volume":0.5}""", "{}" })
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.PutAsync(path + "/volume", content, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        using var unknown = await client.PostAsync(path + "/unknown", null, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using var final = await client.GetAsync(path, cancellationToken);
        Assert.Equal(previous with { Volume = 100 }, await ReadSnapshot(final));

        async Task<PlaybackSnapshot> Act(string action)
        {
            using var response = await client.PostAsync($"{path}/{action}", null, cancellationToken);
            return await ReadSnapshot(response);
        }

        async Task<PlaybackSnapshot> ReadSnapshot(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var snapshot = Assert.IsType<PlaybackSnapshot>(
                await response.Content.ReadFromJsonAsync<PlaybackSnapshot>(cancellationToken));
            Assert.InRange(snapshot.ProgressMs, 0, snapshot.Track?.DurationMs ?? 0);
            Assert.InRange(snapshot.Volume, 0, 100);
            return snapshot;
        }
    }
}
