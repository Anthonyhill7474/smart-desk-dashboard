using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class IntegrationStatusApiTests
{
    private const string Path = "/api/settings/integrations";

    [Theory]
    [InlineData(null, "configured")]
    [InlineData("Disconnected", "disconnected")]
    [InlineData("Loading", "loading")]
    [InlineData("Available", "available")]
    [InlineData("Stale", "stale")]
    [InlineData("Error", "error")]
    [InlineData("999", "error")]
    public async Task ProductionStatusUsesAnExplicitReadOnlyAllowlist(string? fakeState, string expected)
    {
        var source = fakeState is null ? null : new FakeSpotifyStatus(() => Enum.Parse<SpotifyConnectionState>(fakeState));
        await WithHost("Production", true, source, async (_, client, token) =>
        {
            await AssertStatus(client, Path, expected, token);

            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
            {
                using var request = new HttpRequestMessage(method, Path)
                {
                    Content = JsonContent.Create(new { enabled = false, clientSecret = "replacement-secret" })
                };
                using var response = await client.SendAsync(request, token);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
                Assert.DoesNotContain("replacement-secret", await response.Content.ReadAsStringAsync(token));
            }

            await AssertStatus(client, $"{Path}?enabled=false&spotify=unlisted-value", expected, token);
        });
    }

    [Theory]
    [InlineData(null, "disconnected")]
    [InlineData(false, "disconnected")]
    [InlineData(true, "error")]
    public async Task MissingConfigurationAndIntegrationFailureLeaveDashboardFunctionsAvailable(
        bool? enabled, string expected)
    {
        var source = new FakeSpotifyStatus(() => throw new InvalidOperationException(
            "test-only-secret test-only-token https://private.example.test/test-path test-only-body"));
        await WithHost("Development", enabled, source, async (services, client, token) =>
        {
            await AssertStatus(client, Path, expected, token);
            Assert.Equal("healthy", (await client.GetFromJsonAsync<JsonElement>("/api/health", token))
                .GetProperty("status").GetString());

            using var navigation = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
            Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
            Assert.Equal("productivity", (await navigation.Content.ReadFromJsonAsync<JsonElement>(token))
                .GetProperty("activePageId").GetString());

            using var task = await client.PostAsJsonAsync("/api/tasks", new { title = "Fixture task" }, token);
            Assert.Equal(HttpStatusCode.Created, task.StatusCode);
            var tasks = await client.GetFromJsonAsync<JsonElement>("/api/tasks", token);
            Assert.Equal("Fixture task", Assert.Single(tasks.EnumerateArray()).GetProperty("title").GetString());

            var dispatched = Channel.CreateUnbounded<ButtonEvent>();
            services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input =>
            {
                if (input is ButtonEvent button)
                    dispatched.Writer.TryWrite(button);
            };
            using var simulated = await client.PostAsJsonAsync("/api/simulator/buttons",
                new { button = 1, edge = "Pressed" }, token);
            Assert.Equal(HttpStatusCode.NoContent, simulated.StatusCode);
            Assert.Equal(ButtonId.Button1, (await dispatched.Reader.ReadAsync(token)).Button);
            Assert.Equal("home", (await client.GetFromJsonAsync<JsonElement>("/api/navigation", token))
                .GetProperty("activePageId").GetString());
        });
    }

    private static async Task AssertStatus(HttpClient client, string path, string expected, CancellationToken token)
    {
        using var response = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(token);
        var fields = Assert.IsType<JsonDocument>(body).RootElement;
        Assert.Equal(4, fields.EnumerateObject().Count());
        Assert.Equal(expected, fields.GetProperty("spotify").GetString());
        Assert.Equal("disabled", fields.GetProperty("spotifyAuthorization").GetString());
        Assert.False(fields.GetProperty("spotifyPlaybackSelected").GetBoolean());
        Assert.False(fields.GetProperty("spotifyLoopbackAvailable").GetBoolean());
    }

    private static async Task WithHost(string environment, bool? enabled, ISpotifyStatusSource? source,
        Func<IServiceProvider, HttpClient, CancellationToken, Task> verify)
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-integration-status-");
        try
        {
            List<string> args = ["--environment", environment, "--urls", "http://127.0.0.1:0",
                "--Hardware:Provider", "Simulated", "--Tasks:DataDirectory", directory.FullName,
                "--Spotify:ClientSecret", "test-only-secret", "--Spotify:AccessToken", "test-only-token",
                "--Spotify:PrivateUrl", "https://private.example.test/test-path", "--Spotify:ResponseBody", "test-only-body"];
            if (enabled is bool isEnabled)
                args.AddRange(["--Spotify:Enabled", isEnabled.ToString()]);

            await using var app = Program.BuildApplication(args.ToArray(), configureServices: services =>
            {
                if (source is not null)
                    services.AddSingleton(source);
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await app.StartAsync(timeout.Token);
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
                {
                    BaseAddress = new Uri(Assert.Single(app.Urls))
                };
                await verify(app.Services, client, timeout.Token);
            }
            finally
            {
                await app.StopAsync();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class FakeSpotifyStatus(Func<SpotifyConnectionState> read) : ISpotifyStatusSource
    {
        public SpotifyConnectionState GetState() => read();
    }
}
