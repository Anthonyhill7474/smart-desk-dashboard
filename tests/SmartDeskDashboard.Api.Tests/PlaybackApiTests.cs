using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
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

    [Fact]
    public async Task TouchAndSimulatedControlsShareAnAsyncProviderAndContinueAfterFailure()
    {
        var provider = new FailingPlaybackProvider();
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"],
            configureServices: services => services.AddSingleton<IPlaybackProvider>(provider));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var dispatched = Channel.CreateUnbounded<HardwareEvent>();
        app.Services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input =>
        {
            if (input is not HardwareAvailabilityChanged)
                dispatched.Writer.TryWrite(input);
        };
        await app.StartAsync(token);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };

        await SelectPage("spotify");
        using var volume = await client.PutAsJsonAsync("/api/playback/volume", new { volume = 72 }, token);
        Assert.Equal(HttpStatusCode.OK, volume.StatusCode);
        Assert.Equal(72, (await volume.Content.ReadFromJsonAsync<PlaybackSnapshot>(token))!.Volume);
        using var play = await client.PostAsync("/api/playback/play", null, token);
        Assert.Equal(HttpStatusCode.OK, play.StatusCode);
        Assert.True((await play.Content.ReadFromJsonAsync<PlaybackSnapshot>(token))!.IsPlaying);

        try
        {
            await PressButton(4);
            await provider.PreviousStarted.Task.WaitAsync(token);
            await PressButton(5);
            await Rotate("Clockwise");
            await Rotate("CounterClockwise");
            await Rotate("Click");

            await SelectPage("productivity");
            var timer = await client.GetFromJsonAsync<FocusTimerSnapshot>("/api/focus-timer", token);
            Assert.Equal(1500, timer!.DurationSeconds);
            await SelectPage("spotify");
            Assert.False(dispatched.Reader.TryRead(out _));
        }
        finally
        {
            provider.ReleasePrevious.TrySetResult();
        }

        HardwareEvent[] expectedInputs =
        [
            new ButtonEvent(ButtonId.Button4, InputEdge.Pressed),
            new ButtonEvent(ButtonId.Button5, InputEdge.Pressed),
            new EncoderRotationEvent(EncoderDirection.Clockwise),
            new EncoderRotationEvent(EncoderDirection.CounterClockwise),
            new EncoderButtonEvent(InputEdge.Pressed),
            new EncoderButtonEvent(InputEdge.Released)
        ];
        foreach (var input in expectedInputs)
            Assert.Equal(input, await dispatched.Reader.ReadAsync(token));

        var snapshot = await client.GetFromJsonAsync<PlaybackSnapshot>("/api/playback", token);
        Assert.NotNull(snapshot);
        Assert.Equal("Paper Antenna", snapshot.Track?.Title);
        Assert.Equal(72, snapshot.Volume);
        Assert.False(snapshot.IsPlaying);

        using var failed = await client.PostAsync("/api/playback/previous", null, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal("application/problem+json", failed.Content.Headers.ContentType?.MediaType);
        var problem = await failed.Content.ReadAsStringAsync(token);
        Assert.Contains("Playback unavailable", problem);
        Assert.DoesNotContain(FailingPlaybackProvider.FailureDetails, problem);

        await PressButton(2);
        Assert.Equal(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed), await dispatched.Reader.ReadAsync(token));
        Assert.Equal("calendar", (await client.GetFromJsonAsync<NavigationSnapshot>("/api/navigation", token))!.ActivePageId);
        await PressButton(2);
        Assert.Equal(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed), await dispatched.Reader.ReadAsync(token));
        Assert.Equal("weather", (await client.GetFromJsonAsync<NavigationSnapshot>("/api/navigation", token))!.ActivePageId);
        await PressButton(2);
        await Rotate("Clockwise");
        Assert.Equal(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new EncoderRotationEvent(EncoderDirection.Clockwise), await dispatched.Reader.ReadAsync(token));
        Assert.Equal("productivity", (await client.GetFromJsonAsync<NavigationSnapshot>("/api/navigation", token))!.ActivePageId);
        Assert.Equal(1560, (await client.GetFromJsonAsync<FocusTimerSnapshot>("/api/focus-timer", token))!.DurationSeconds);
        Assert.Equal(new PlaybackCommand[]
        {
            new(PlaybackAction.SetVolume, 72), new(PlaybackAction.Play), new(PlaybackAction.Previous),
            new(PlaybackAction.Next), new(PlaybackAction.AdjustVolume, 5), new(PlaybackAction.AdjustVolume, -5),
            new(PlaybackAction.Toggle), new(PlaybackAction.Previous)
        }, provider.Commands.ToArray());
        await app.StopAsync(token);

        async Task SelectPage(string pageId)
        {
            using var response = await client.PutAsJsonAsync("/api/navigation", new { pageId }, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        async Task PressButton(int button)
        {
            using var response = await client.PostAsJsonAsync("/api/simulator/buttons", new { button, edge = "Pressed" }, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        async Task Rotate(string action)
        {
            using var response = await client.PostAsJsonAsync("/api/simulator/encoder", new { action }, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("Unavailable")]
    [InlineData("Unrecognized")]
    public async Task UnavailablePlaybackReportsServiceUnavailableWhileHostRemainsHealthy(string selection)
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--Playback:Provider", selection, "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        using var read = await client.GetAsync("/api/playback", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, read.StatusCode);
        Assert.True(read.Headers.CacheControl?.NoStore);
        using var play = await client.PostAsync("/api/playback/play", null, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, play.StatusCode);
        using var volume = await client.PutAsJsonAsync("/api/playback/volume", new { volume = 60 }, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, volume.StatusCode);
        using var invalidVolume = await client.PutAsJsonAsync("/api/playback/volume", new { volume = -1 }, token);
        Assert.Equal(HttpStatusCode.BadRequest, invalidVolume.StatusCode);
        using var health = await client.GetAsync("/api/health", token);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        await app.StopAsync(token);
    }

    private sealed class FailingPlaybackProvider : IPlaybackProvider
    {
        internal const string FailureDetails = "Private provider details";
        private readonly IPlaybackProvider mock = MockPlayback.CreateDefault(TimeProvider.System);

        internal System.Collections.Concurrent.ConcurrentQueue<PlaybackCommand> Commands { get; } = new();
        internal TaskCompletionSource PreviousStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleasePrevious { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<PlaybackResult<PlaybackSnapshot>> GetSnapshotAsync(CancellationToken token) => mock.GetSnapshotAsync(token);

        public async ValueTask<PlaybackResult<PlaybackSnapshot>> ExecuteAsync(PlaybackCommand command, CancellationToken token)
        {
            Commands.Enqueue(command);
            if (command.Action == PlaybackAction.Previous)
            {
                PreviousStarted.TrySetResult();
                await ReleasePrevious.Task.WaitAsync(token);
                throw new InvalidOperationException(FailureDetails);
            }

            return await mock.ExecuteAsync(command, token);
        }
    }

    internal static async Task VerifyPlaybackApi(HttpClient client, CancellationToken cancellationToken)
    {
        const string path = "/api/playback";
        using var initialResponse = await client.GetAsync(path, cancellationToken);
        Assert.True(initialResponse.Headers.CacheControl?.NoStore);
        var initial = await ReadSnapshot(initialResponse);
        var first = Assert.IsType<PlaybackTrack>(initial.Track);
        Assert.Equal("Window Signal", first.Title);
        Assert.Equal("Copper Meridian", first.Artist);
        Assert.Equal("Quiet Orbit", first.Album);
        Assert.Equal("window-signal", first.LyricsFixtureId);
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
        Assert.Equal("Paper Antenna", Assert.IsType<PlaybackTrack>(next.Track).Title);
        Assert.Null(next.Track.ArtworkUrl);
        Assert.Null(next.Track.LyricsFixtureId);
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
            Assert.InRange(Assert.IsType<int>(snapshot.Volume), 0, 100);
            return snapshot;
        }
    }
}
