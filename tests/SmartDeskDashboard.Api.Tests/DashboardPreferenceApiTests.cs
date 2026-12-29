using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class DashboardPreferenceApiTests : IDisposable
{
    private const string Route = "/api/settings/preferences";
    private const string AppearanceRoute = Route + "/appearance";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("smart-desk-preferences-api-");
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));

    [Theory]
    [InlineData("Development", "simulated", HttpStatusCode.NoContent)]
    [InlineData("Production", "unavailable", HttpStatusCode.NotFound)]
    public async Task PreferencesSurviveHostRestartAndDoNotControlProviders(
        string environment, string hardwareProvider, HttpStatusCode simulatorStatus)
    {
        var appearance = new AppearancePreferences("automatic", "paper", "carbon", "06:30", "midnight", "22:45");
        var requested = new DashboardPreferences("Example City", "Pacific/Auckland", []) { Appearance = appearance };
        await WithHost(environment, async (client, token) =>
        {
            using var defaults = await client.GetAsync(Route, token);
            await AssertPreferences(defaults, DashboardPreferences.Defaults, token);
            using var saved = await client.PutAsJsonAsync(Route, requested, token);
            await AssertPreferences(saved, requested, token);

            using var legacyWrite = await client.PutAsJsonAsync(Route,
                new DashboardPreferences(requested.Location, requested.TimeZone, requested.EnabledModules), token);
            await AssertPreferences(legacyWrite, requested, token);

            using var invalidZone = await client.PutAsJsonAsync(Route, requested with { TimeZone = "Mars/Olympus" }, token);
            Assert.Equal(HttpStatusCode.BadRequest, invalidZone.StatusCode);

            using var equalStarts = await client.PutAsJsonAsync(Route,
                requested with { Appearance = appearance with { NightStart = appearance.DayStart } }, token);
            Assert.Equal(HttpStatusCode.BadRequest, equalStarts.StatusCode);
            var problem = await equalStarts.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Contains("Use fixed mode", problem.GetProperty("detail").GetString());

            foreach (var invalidAppearance in new[]
            {
                "null", "{}", "{\"mode\":\"automatic\"}",
                """{"mode":"automatic","fixedPalette":"paper","dayPalette":"carbon","dayStart":"06:30","nightPalette":"midnight","nightStart":"22:45","accessToken":"fixture-value"}"""
            })
            {
                using var input = new StringContent(
                    $$"""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"appearance":{{invalidAppearance}}}""",
                    Encoding.UTF8, "application/json");
                using var rejected = await client.PutAsync(Route, input, token);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                Assert.DoesNotContain("fixture-value", await rejected.Content.ReadAsStringAsync(token));
            }

            foreach (var field in new[] { "hardwareProvider", "playbackProvider", "accessToken", "clientSecret" })
            {
                using var input = new StringContent(
                    $$"""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"{{field}}":"fixture-value"}""",
                    Encoding.UTF8, "application/json");
                using var rejected = await client.PutAsync(Route, input, token);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                Assert.DoesNotContain("fixture-value", await rejected.Content.ReadAsStringAsync(token));
            }
        });

        await WithHost(environment, async (client, token) =>
        {
            using var restored = await client.GetAsync(Route, token);
            await AssertPreferences(restored, requested, token);
            var settings = await client.GetFromJsonAsync<JsonElement>("/api/settings", token);
            Assert.Equal(hardwareProvider, settings.GetProperty("hardwareProvider").GetString());
            using var simulator = await client.GetAsync("/api/simulator/buttons", token);
            Assert.Equal(simulatorStatus, simulator.StatusCode);
            var integrations = await client.GetFromJsonAsync<JsonElement>("/api/settings/integrations", token);
            Assert.Equal("disconnected", integrations.GetProperty("spotify").GetString());
        });
    }

    [Fact]
    public async Task AppearanceOnlySavePreservesLatestGeneralPreferencesAcrossHostRestart()
    {
        var general = new DashboardPreferences("Example City", "UTC", ["productivity"]);
        var appearance = AppearancePreferences.Defaults with { Mode = "fixed", FixedPalette = "midnight" };
        var expected = general with { Appearance = appearance };

        await WithHost("Development", async (client, token) =>
        {
            using var original = await client.PutAsJsonAsync(Route, general, token);
            await AssertPreferences(original, general with { Appearance = AppearancePreferences.Defaults }, token);

            using var saved = await client.PutAsJsonAsync(AppearanceRoute, appearance, token);
            await AssertPreferences(saved, expected, token);

            using var invalid = await client.PutAsJsonAsync(AppearanceRoute,
                appearance with { NightStart = appearance.DayStart }, token);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

            using var unchanged = await client.GetAsync(Route, token);
            await AssertPreferences(unchanged, expected, token);
        });

        await WithHost("Production", async (client, token) =>
        {
            using var restored = await client.GetAsync(Route, token);
            await AssertPreferences(restored, expected, token);
        });
    }

    [Theory]
    [InlineData("""{"accessToken":"fixture-value"}""")]
    [InlineData("""{"location":null,"timeZone":"Australia/Melbourne","enabledModules":[],"appearance":{"mode":"automatic","fixedPalette":"carbon","dayPalette":"paper","dayStart":"07:00","nightPalette":"carbon","nightStart":"07:00"}}""")]
    public async Task CorruptPreferencesReturnRecoveryInstructionsAndOtherApisStillWork(string original)
    {
        var path = Path.Combine(directory.FullName, "preferences.json");
        File.WriteAllText(path, original);

        await WithHost("Production", async (client, token) =>
        {
            using var read = await client.GetAsync(Route, token);
            await AssertCorruption(read, token);
            using var write = await client.PutAsJsonAsync(Route, DashboardPreferences.Defaults, token);
            await AssertCorruption(write, token);
            using var appearanceWrite = await client.PutAsJsonAsync(AppearanceRoute, AppearancePreferences.Defaults, token);
            await AssertCorruption(appearanceWrite, token);
            Assert.Equal(original, File.ReadAllText(path));

            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", token);
            Assert.Equal("healthy", health.GetProperty("status").GetString());
            using var createTask = await client.PostAsJsonAsync("/api/tasks", new { title = "Fixture task" }, token);
            Assert.Equal(HttpStatusCode.Created, createTask.StatusCode);
            using var navigate = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
            navigate.EnsureSuccessStatusCode();
            var state = await navigate.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal("productivity", state.GetProperty("activePageId").GetString());
            using var playback = await client.PostAsync("/api/playback/play", null, token);
            playback.EnsureSuccessStatusCode();

            File.Move(path, path + ".backup");
            using var recovered = await client.GetAsync(Route, token);
            await AssertPreferences(recovered, DashboardPreferences.Defaults, token);
            Assert.Equal(original, File.ReadAllText(path + ".backup"));
        });
    }

    private async Task WithHost(string environment, Func<HttpClient, CancellationToken, Task> verify)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--urls", "http://127.0.0.1:0",
                "--Hardware:Provider", "Simulated", "--Integrations:Spotify:Provider", "Disabled",
                "--Playback:Provider", "Mock", "--Spotify:Enabled", "false", "--Spotify:ClientSecret", "fixture-secret",
                "--Preferences:DataDirectory", directory.FullName, "--Tasks:DataDirectory", directory.FullName]);
        await app.StartAsync(timeout.Token);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        try
        {
            await verify(client, timeout.Token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task AssertPreferences(
        HttpResponseMessage response, DashboardPreferences expected, CancellationToken token)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal(["appearance", "enabledModules", "location", "timeZone"],
            body.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(expected.Location, body.GetProperty("location").GetString());
        Assert.Equal(expected.TimeZone, body.GetProperty("timeZone").GetString());
        Assert.Equal(expected.EnabledModules, body.GetProperty("enabledModules").EnumerateArray().Select(value => value.GetString()));
        var appearance = body.GetProperty("appearance");
        Assert.Equal(["dayPalette", "dayStart", "fixedPalette", "mode", "nightPalette", "nightStart"],
            appearance.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(expected.Appearance, appearance.Deserialize<AppearancePreferences>(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static async Task AssertCorruption(HttpResponseMessage response, CancellationToken token)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var contents = await response.Content.ReadAsStringAsync(token);
        Assert.DoesNotContain("fixture-value", contents);
        var problem = JsonSerializer.Deserialize<JsonElement>(contents);
        Assert.Equal("urn:smart-desk-dashboard:problem:preference-storage-corrupted", problem.GetProperty("type").GetString());
        Assert.Contains("back up preferences.json", problem.GetProperty("detail").GetString());
    }

    public void Dispose()
    {
        timeout.Dispose();
        directory.Delete(recursive: true);
    }
}
