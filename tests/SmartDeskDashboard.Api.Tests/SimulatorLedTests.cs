using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class SimulatorLedTests
{
    private const string LedPath = "/api/simulator/leds";

    [Fact]
    public async Task TimerActionsSetSimulatorOutputThroughTheHardwareProvider()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        using var client = CreateClient(app);
        await VerifyTimerLighting(client, app.Services, timeout.Token);
    }

    private static async Task VerifyTimerLighting(HttpClient client, IServiceProvider services, CancellationToken token)
    {
        var hardware = Assert.IsType<SimulatedHardwareProvider>(services.GetRequiredService<IHardwareProvider>());
        var independent = new RgbColor(13, 28, 46);
        using var write = await client.PutAsJsonAsync(LedPath + "/1", independent, token);
        Assert.Equal(HttpStatusCode.NoContent, write.StatusCode);

        await ApplyTimerAction("start", FocusTimerStatus.Running);
        await WaitForColor(new RgbColor(0, 96, 255));
        using var navigation = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
        Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
        using var click = await client.PostAsJsonAsync("/api/simulator/encoder", new { action = "Click" }, token);
        Assert.Equal(HttpStatusCode.NoContent, click.StatusCode);
        var paused = new RgbColor(255, 160, 0);
        await WaitForColor(paused);

        await SetAvailability(false);
        await ApplyTimerAction("resume", FocusTimerStatus.Running);
        var disconnected = await ReadColors();
        Assert.Equal(paused, disconnected[2].Color);
        Assert.Equal(paused, hardware.GetLedColor(LedId.Led3));
        await SetAvailability(true);
        await WaitForColor(new RgbColor(0, 96, 255));
        await ApplyTimerAction("reset", FocusTimerStatus.Idle);
        await WaitForColor(RgbColor.Off);

        async Task ApplyTimerAction(string action, FocusTimerStatus status)
        {
            using var response = await client.PostAsync("/api/focus-timer/" + action, null, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(status, (await response.Content.ReadFromJsonAsync<FocusTimerSnapshot>(token))?.Status);
        }

        async Task SetAvailability(bool available)
        {
            using var response = await client.PutAsJsonAsync(
                "/api/simulator/availability", new { isAvailable = available }, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        async Task<LedCommand[]> ReadColors() =>
            Assert.IsType<LedCommand[]>(await client.GetFromJsonAsync<LedCommand[]>(LedPath, token));

        async Task WaitForColor(RgbColor expected)
        {
            var colors = await ReadColors();
            while (colors[2].Color != expected)
            {
                await Task.Delay(10, token);
                colors = await ReadColors();
            }
            Assert.Equal(new LedCommand(LedId.Led1, independent), colors[0]);
            Assert.Equal(new LedCommand(LedId.Led2, RgbColor.Off), colors[1]);
            Assert.Equal(new LedCommand(LedId.Led3, expected), colors[2]);
            foreach (var led in colors)
                Assert.Equal(led.Color, hardware.GetLedColor(led.Led));
        }
    }

    [Fact]
    public async Task SimulatorReadsAndWritesSharedOutputAndRejectsInvalidOrUnavailableWrites()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(app);
        var output = app.Services.GetRequiredService<LedOutput>();
        var hardware = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());

        var first = new LedCommand(LedId.Led1, new RgbColor(255, 0, 64));
        Assert.Equal(LedWriteResult.Applied, await output.SetAsync(first, token));
        var second = new LedCommand(LedId.Led2, new RgbColor(0, 255, 128));
        using var write = await client.PutAsJsonAsync(LedPath + "/2", second.Color, token);
        Assert.Equal(HttpStatusCode.NoContent, write.StatusCode);
        var expected = new[] { first, second, new LedCommand(LedId.Led3, RgbColor.Off) };
        Assert.Equal(expected, output.GetSnapshot());
        Assert.Equal(second.Color, hardware.GetLedColor(second.Led));
        await AssertSnapshot();

        foreach (var (id, body) in new (string, object)[]
        {
            ("0", first.Color),
            ("4", first.Color),
            ("abc", first.Color),
            ("2", new { red = -1, green = 0, blue = 0 }),
            ("2", new { red = 0, green = 256, blue = 0 }),
            ("2", new { red = 0, green = 0, blue = 0.5 }),
            ("2", new { red = "0", green = 0, blue = 0 }),
            ("2", new { red = 0, green = 0, blue = (int?)null }),
            ("2", new { red = 0, blue = 0 })
        })
        {
            using var rejection = await client.PutAsJsonAsync(LedPath + "/" + id, body, token);
            Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
            Assert.Equal("application/problem+json", rejection.Content.Headers.ContentType?.MediaType);
            await AssertSnapshot();
        }

        await hardware.DisposeAsync();
        using var unavailable = await client.PutAsJsonAsync(LedPath + "/2", RgbColor.Off, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        var problem = await unavailable.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(token);
        Assert.Equal("LED output could not be applied", problem?.Title);
        await AssertSnapshot();
        foreach (var led in expected)
            Assert.Equal(led.Color, hardware.GetLedColor(led.Led));

        using var health = await client.GetAsync("/api/health", token);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var navigation = await client.PutAsJsonAsync("/api/navigation", new { pageId = "spotify" }, token);
        Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
        await app.StopAsync(token);

        async Task AssertSnapshot()
        {
            using var response = await client.GetAsync(LedPath, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(expected, await response.Content.ReadFromJsonAsync<LedCommand[]>(token));
        }
    }

    [Fact]
    public async Task DiagnosticOverridesHoldOffAndRestoreTheLatestApplicationOutput()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(app);
        var output = app.Services.GetRequiredService<LedOutput>();
        var hardware = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());

        var red = new RgbColor(255, 0, 0);
        var green = new RgbColor(0, 255, 0);
        var blue = new RgbColor(0, 0, 255);
        var amber = new RgbColor(255, 160, 0);
        Assert.Equal(LedWriteResult.Applied, await output.SetAsync(new LedCommand(LedId.Led1, red), token));
        using var first = await client.PutAsJsonAsync(LedPath + "/1", red, token);
        using var second = await client.PutAsJsonAsync(LedPath + "/2", green, token);
        using var third = await client.PutAsJsonAsync(LedPath + "/3", blue, token);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, third.StatusCode);
        AssertColors(red, green, blue);

        using var off = await client.PutAsJsonAsync(LedPath + "/2", RgbColor.Off, token);
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
        AssertColors(red, RgbColor.Off, blue);

        using var allOff = await client.PutAsync(LedPath + "/all-off", null, token);
        Assert.Equal(HttpStatusCode.NoContent, allOff.StatusCode);
        AssertColors(RgbColor.Off, RgbColor.Off, RgbColor.Off);
        Assert.Equal([LedId.Led1, LedId.Led2, LedId.Led3], output.GetUpdate().OverriddenLeds);

        Assert.Equal(LedWriteResult.Applied, await output.SetAsync(new LedCommand(LedId.Led3, amber), token));
        AssertColors(RgbColor.Off, RgbColor.Off, RgbColor.Off);

        Assert.True(hardware.TrySetAvailability(false));
        using var unavailable = await client.DeleteAsync(LedPath + "/overrides", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal([LedId.Led1, LedId.Led2, LedId.Led3], output.GetUpdate().OverriddenLeds);
        AssertColors(RgbColor.Off, RgbColor.Off, RgbColor.Off);

        Assert.True(hardware.TrySetAvailability(true));
        using var restore = await client.DeleteAsync(LedPath + "/overrides", token);
        Assert.Equal(HttpStatusCode.NoContent, restore.StatusCode);
        Assert.Empty(output.GetUpdate().OverriddenLeds);
        AssertColors(red, RgbColor.Off, amber);

        void AssertColors(params RgbColor[] expected)
        {
            var applied = output.GetSnapshot();
            Assert.Equal(expected, applied.Select(command => command.Color));
            Assert.All(applied, command => Assert.Equal(command.Color, hardware.GetLedColor(command.Led)));
        }
    }

    [Theory]
    [InlineData("Production", "Simulated")]
    [InlineData("Development", "Unavailable")]
    public async Task HostWithoutSimulatorExposesNoLedRoutes(string environment, string provider)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--Hardware:Provider", provider, "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(app);
        using var read = await client.GetAsync(LedPath, token);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        using var write = await client.PutAsJsonAsync(LedPath + "/1", RgbColor.Off, token);
        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        using var allOff = await client.PutAsync(LedPath + "/all-off", null, token);
        Assert.Equal(HttpStatusCode.NotFound, allOff.StatusCode);
        using var restore = await client.DeleteAsync(LedPath + "/overrides", token);
        Assert.Equal(HttpStatusCode.NotFound, restore.StatusCode);
        await app.StopAsync(token);
    }

    private static HttpClient CreateClient(WebApplication app) =>
        new(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
}
