using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class WeatherApiTests
{
    [Theory]
    [InlineData("Development", "forecast", false, "available")]
    [InlineData("Production", "forecast", false, "available")]
    [InlineData("Development", "unavailable", false, "unavailable")]
    [InlineData("Production", "forecast", true, "unavailable")]
    public async Task ReadOnlyWeatherAndOtherModulesWorkWithSyntheticConfiguration(
        string environment, string scenario, bool invalidLocation, string status)
    {
        var data = Directory.CreateTempSubdirectory("smart-desk-weather-fixtures-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            await using var app = Program.BuildApplication(
                ["--environment", environment, "--urls", "http://127.0.0.1:0",
                    "--Integrations:Spotify:Provider", "Disabled", "--Playback:Provider", "Mock",
                    "--Tasks:DataDirectory", data.FullName, "--Preferences:DataDirectory", data.FullName,
                    "--Weather:MockScenario", scenario, "--Weather:Location:Name", "Fixture Harbour",
                    "--Weather:Location:Latitude", invalidLocation ? "91" : "-33.25",
                    "--Weather:Location:Longitude", "151.4", "--Weather:Location:TimeZone", "Pacific/Auckland"],
                configureServices: services => services.AddSingleton<TimeProvider>(new WeatherForecastTests.FixtureClock()));
            await app.StartAsync(token);
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
                {
                    BaseAddress = new Uri(Assert.Single(app.Urls))
                };
                using var response = await client.GetAsync("/api/weather", token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal(status, snapshot.GetProperty("status").GetString());
                var location = snapshot.GetProperty("location");
                var forecast = snapshot.GetProperty("forecast");
                if (invalidLocation)
                {
                    Assert.Equal(JsonValueKind.Null, location.ValueKind);
                    Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("lastAttemptAt").ValueKind);
                }
                else
                {
                    Assert.Equal("Fixture Harbour", location.GetProperty("name").GetString());
                    Assert.Equal("Pacific/Auckland", location.GetProperty("timeZone").GetString());
                    Assert.Equal("2026-10-03T15:30:00+00:00", snapshot.GetProperty("lastAttemptAt").GetString());
                }
                if (status == "available")
                {
                    Assert.Equal("Synthetic weather fixture", forecast.GetProperty("attribution").GetString());
                    Assert.Equal(21, forecast.GetProperty("current").GetProperty("temperatureCelsius").GetInt32());
                    Assert.Equal("2026-10-04T04:30:00+13:00", forecast.GetProperty("current").GetProperty("observedAt").GetString());
                    Assert.Equal(65, forecast.GetProperty("hourly")[0].GetProperty("precipitationProbabilityPercent").GetInt32());
                    var today = forecast.GetProperty("daily")[0];
                    Assert.Equal(24, today.GetProperty("highCelsius").GetInt32());
                    Assert.Equal(13, today.GetProperty("lowCelsius").GetInt32());
                    Assert.Equal("Partly cloudy", today.GetProperty("conditions").GetString());
                    Assert.Equal("2026-10-03T15:30:00+00:00", snapshot.GetProperty("lastUpdatedAt").GetString());
                }
                else
                {
                    Assert.Equal(JsonValueKind.Null, forecast.ValueKind);
                    Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("lastUpdatedAt").ValueKind);
                }

                using var write = await client.PostAsJsonAsync("/api/weather", new { latitude = 0 }, token);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
                var health = await client.GetFromJsonAsync<JsonElement>("/api/health", token);
                Assert.Equal("healthy", health.GetProperty("status").GetString());
                using var navigation = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
                Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
                using var task = await client.PostAsJsonAsync("/api/tasks", new { title = "Weather fixture task" }, token);
                Assert.Equal(HttpStatusCode.Created, task.StatusCode);
            }
            finally
            {
                await app.StopAsync();
            }
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }
}
