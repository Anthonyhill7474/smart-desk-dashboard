using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class DeviceSettingsApiTests
{
    private const string Path = "/api/settings";

    [Theory]
    [InlineData("Development", "Simulated", "simulated", true)]
    [InlineData("Development", "unknown-provider", "unavailable", false)]
    [InlineData("Production", "Simulated", "unavailable", false)]
    public async Task SettingsExposeOnlyAllowedFieldsAndRejectWrites(
        string environment, string configuredProvider, string effectiveProvider, bool isAvailable)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--urls", "http://127.0.0.1:0",
                "--Hardware:Provider", configuredProvider, "--Hardware:Unknown", "unlisted-value",
                "--Spotify:ClientSecret", "test-only-secret"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            await VerifySettings(client, effectiveProvider, isAvailable, timeout.Token);
            if (isAvailable)
                await VerifySimulatorTransitions(client, timeout.Token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    internal static async Task VerifySettings(
        HttpClient client, string provider, bool isAvailable, CancellationToken token)
    {
        await AssertSnapshot(client, Path, provider, isAvailable, token);

        var requestedProvider = provider == "simulated" ? "unavailable" : "simulated";
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            using var write = new HttpRequestMessage(method, Path)
            {
                Content = JsonContent.Create(new { hardwareProvider = requestedProvider })
            };
            using var rejection = await client.SendAsync(write, token);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, rejection.StatusCode);
        }

        await AssertSnapshot(client, $"{Path}?hardwareProvider={requestedProvider}", provider, isAvailable, token);
        await AssertSnapshot(client, Path, provider, isAvailable, token);
    }

    internal static async Task VerifySimulatorTransitions(HttpClient client, CancellationToken token)
    {
        foreach (var available in new[] { false, true })
        {
            using var response = await client.PutAsJsonAsync(
                "/api/simulator/availability", new { isAvailable = available }, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            await AssertSnapshot(client, Path, "simulated", available, token);
        }
    }

    private static async Task AssertSnapshot(
        HttpClient client, string path, string provider, bool isAvailable, CancellationToken token)
    {
        using var response = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(token);
        var settings = Assert.IsType<JsonDocument>(body).RootElement;
        Assert.Equal(new[] { "hardwareProvider", "isHardwareAvailable" },
            settings.EnumerateObject().Select(field => field.Name).OrderBy(name => name));
        Assert.Equal(provider, settings.GetProperty("hardwareProvider").GetString());
        Assert.Equal(isAvailable, settings.GetProperty("isHardwareAvailable").GetBoolean());
    }
}
