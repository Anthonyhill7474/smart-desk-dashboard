using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class PageControlsTests
{
    [Fact]
    public async Task SpotifyButtonsUseOppositeTrackDirectionsAndRotationClampsVolume()
    {
        var navigation = new DashboardNavigation();
        navigation.SelectPage("spotify");
        var playback = new MockPlayback(TimeProvider.System,
            new PlaybackTrack("First", "", "", null, 1000),
            new PlaybackTrack("Second", "", "", null, 1000),
            new PlaybackTrack("Third", "", "", null, 1000));
        using var timer = new FocusTimer(TimeProvider.System);
        var controls = new PageControls(navigation, new GlobalNavigationControls(navigation), new Playback(playback, NullLogger<Playback>.Instance), timer);

        Assert.True(await controls.HandleAsync(new ButtonEvent(ButtonId.Button4, InputEdge.Pressed), CancellationToken.None));
        Assert.Equal("Third", playback.GetSnapshot().Track?.Title);
        Assert.False(await controls.HandleAsync(new ButtonEvent(ButtonId.Button4, InputEdge.Released), CancellationToken.None));
        Assert.Equal("Third", playback.GetSnapshot().Track?.Title);
        Assert.True(await controls.HandleAsync(new ButtonEvent(ButtonId.Button5, InputEdge.Pressed), CancellationToken.None));
        Assert.Equal("First", playback.GetSnapshot().Track?.Title);

        playback.SetVolume(98);
        Assert.True(await controls.HandleAsync(new EncoderRotationEvent(EncoderDirection.Clockwise), CancellationToken.None));
        Assert.Equal(100, playback.GetSnapshot().Volume);
        playback.SetVolume(2);
        Assert.True(await controls.HandleAsync(new EncoderRotationEvent(EncoderDirection.CounterClockwise), CancellationToken.None));
        Assert.Equal(0, playback.GetSnapshot().Volume);
    }

    [Fact]
    public async Task SimulatorRoutesToTheActivePageAndUpdatesDiagnostics()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        var dispatched = ObserveInputs(app.Services);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        await VerifyControls(client, dispatched, timeout.Token);
    }

    private static ChannelReader<HardwareEvent> ObserveInputs(IServiceProvider services)
    {
        var dispatched = Channel.CreateUnbounded<HardwareEvent>();
        services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input =>
        {
            if (input is not HardwareAvailabilityChanged)
                dispatched.Writer.TryWrite(input);
        };
        return dispatched.Reader;
    }

    private static async Task VerifyControls(
        HttpClient client, ChannelReader<HardwareEvent> dispatched, CancellationToken token)
    {
        using var selection = await client.PutAsJsonAsync("/api/navigation", new { pageId = "spotify" }, token);
        Assert.Equal(HttpStatusCode.OK, selection.StatusCode);
        await AssertMappings("Previous track", "Next track", "Raise volume", "Lower volume", "Play / pause");

        var initialTimer = await ReadTimer();
        await Rotate(EncoderDirection.Clockwise);
        Assert.Equal(55, (await ReadPlayback()).Volume);
        Assert.Equal(initialTimer, await ReadTimer());
        await Rotate(EncoderDirection.CounterClockwise);
        Assert.Equal(50, (await ReadPlayback()).Volume);
        await ClickEncoder();
        Assert.True((await ReadPlayback()).IsPlaying);
        await ClickEncoder();
        Assert.False((await ReadPlayback()).IsPlaying);
        var playback = await ReadPlayback();
        await PressButton(ButtonId.Button5);
        Assert.NotEqual(playback.Track, (await ReadPlayback()).Track);
        await PressButton(ButtonId.Button4);
        Assert.Equal(playback.Track, (await ReadPlayback()).Track);
        playback = await ReadPlayback();

        await PressButton(ButtonId.Button2);
        var calendar = await ReadDashboard();
        Assert.Equal("calendar", calendar.ActivePageId);
        await AssertMappings("Scroll calendar down", "Scroll calendar up");
        await Rotate(EncoderDirection.Clockwise);
        await Rotate(EncoderDirection.Clockwise);
        var scrolled = await ReadDashboard();
        Assert.Equal(calendar.CalendarScrollSteps + 2, scrolled.CalendarScrollSteps);
        Assert.Equal(calendar.ControlRevision + 2, scrolled.ControlRevision);
        await Rotate(EncoderDirection.CounterClockwise);
        await ClickEncoder();
        Assert.Equal(calendar.CalendarScrollSteps + 1, (await ReadDashboard()).CalendarScrollSteps);
        Assert.Equal(initialTimer, await ReadTimer());
        Assert.Equal(playback, await ReadPlayback());

        await PressButton(ButtonId.Button2);
        var weather = await ReadDashboard();
        Assert.Equal("weather", weather.ActivePageId);
        Assert.Null(weather.WeatherSectionRequest);
        await AssertMappings("Show week forecast", "Show today's forecast");
        await Rotate(EncoderDirection.Clockwise);
        var week = await ReadDashboard();
        Assert.Equal(new WeatherSectionRequest("week", 1), week.WeatherSectionRequest);
        Assert.Equal(weather.ControlRevision + 1, week.ControlRevision);
        await Rotate(EncoderDirection.Clockwise);
        Assert.Equal(new WeatherSectionRequest("week", 2), (await ReadDashboard()).WeatherSectionRequest);
        await Rotate(EncoderDirection.CounterClockwise);
        await ClickEncoder();
        Assert.Equal(new WeatherSectionRequest("today", 3), (await ReadDashboard()).WeatherSectionRequest);
        Assert.Equal(weather.CalendarScrollSteps, (await ReadDashboard()).CalendarScrollSteps);
        Assert.Equal(initialTimer, await ReadTimer());
        Assert.Equal(playback, await ReadPlayback());

        await PressButton(ButtonId.Button2);
        var productivity = await ReadDashboard();
        Assert.Equal("productivity", productivity.ActivePageId);
        await AssertMappings("Add one minute", "Subtract one minute", "Start / pause / resume");

        await Rotate(EncoderDirection.Clockwise);
        Assert.Equal(initialTimer.DurationSeconds + 60, (await ReadTimer()).DurationSeconds);
        Assert.Equal(playback, await ReadPlayback());
        var adjusted = await ReadDashboard();
        Assert.Equal(productivity.ControlRevision + 1, adjusted.ControlRevision);
        Assert.Equal(productivity.Revision + 1, adjusted.Revision);
        Assert.Equal(productivity.CalendarScrollSteps, adjusted.CalendarScrollSteps);
        await Rotate(EncoderDirection.CounterClockwise);
        Assert.Equal(initialTimer.DurationSeconds, (await ReadTimer()).DurationSeconds);
        await ClickEncoder();
        var running = await ReadTimer();
        Assert.Equal(FocusTimerStatus.Running, running.Status);
        await Rotate(EncoderDirection.Clockwise);
        Assert.Equal(initialTimer.DurationSeconds, (await ReadTimer()).DurationSeconds);
        await ClickEncoder();
        var paused = await ReadTimer();
        Assert.Equal(FocusTimerStatus.Paused, paused.Status);
        await Rotate(EncoderDirection.CounterClockwise);
        Assert.Equal(paused, await ReadTimer());
        await ClickEncoder();
        var resumed = await ReadTimer();
        Assert.Equal(FocusTimerStatus.Running, resumed.Status);
        Assert.Equal(running.SessionId, resumed.SessionId);
        Assert.Equal(playback, await ReadPlayback());
        await PressButton(ButtonId.Button3);
        Assert.Equal("weather", (await ReadDashboard()).ActivePageId);
        await PressButton(ButtonId.Button3);
        var backToCalendar = await ReadDashboard();
        Assert.Equal("calendar", backToCalendar.ActivePageId);
        Assert.Equal(new WeatherSectionRequest("today", 3), backToCalendar.WeatherSectionRequest);
        await PressButton(ButtonId.Button3);
        Assert.Equal("spotify", (await ReadDashboard()).ActivePageId);
        await PressButton(ButtonId.Button1);
        Assert.Equal("home", (await ReadDashboard()).ActivePageId);
        await AssertMappings();
        await Rotate(EncoderDirection.Clockwise);
        Assert.Equal(playback, await ReadPlayback());
        Assert.Equal(resumed.DurationSeconds, (await ReadTimer()).DurationSeconds);

        async Task AssertMappings(params string[] contextual)
        {
            using var response = await client.GetAsync("/api/diagnostics/control-mappings", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var mappings = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal(new[] { "Home", "Next", "Previous" }.Concat(contextual),
                mappings.EnumerateArray().Select(mapping => mapping.GetProperty("action").GetString()));
        }

        async Task PressButton(ButtonId button) =>
            await Inject("buttons", new { button = (int)button, edge = "Pressed" }, new ButtonEvent(button, InputEdge.Pressed));

        async Task Rotate(EncoderDirection direction) =>
            await Inject("encoder", new { action = direction.ToString() }, new EncoderRotationEvent(direction));

        async Task ClickEncoder() =>
            await Inject("encoder", new { action = "Click" },
                new EncoderButtonEvent(InputEdge.Pressed), new EncoderButtonEvent(InputEdge.Released));

        async Task Inject(string control, object body, params HardwareEvent[] inputs)
        {
            using var response = await client.PostAsJsonAsync("/api/simulator/" + control, body, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            foreach (var input in inputs)
                Assert.Equal(input, await dispatched.ReadAsync(token));
        }

        async Task<PlaybackSnapshot> ReadPlayback() =>
            (await client.GetFromJsonAsync<PlaybackSnapshot>("/api/playback", token))!;
        async Task<FocusTimerSnapshot> ReadTimer() =>
            (await client.GetFromJsonAsync<FocusTimerSnapshot>("/api/focus-timer", token))!;
        async Task<DashboardSnapshot> ReadDashboard() =>
            (await client.GetFromJsonAsync<DashboardSnapshot>("/api/dashboard/state", token))!;
    }
}
