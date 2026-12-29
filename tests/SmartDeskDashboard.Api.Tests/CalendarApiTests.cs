using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class CalendarApiTests
{
    [Theory]
    [InlineData("Development", "events", "available")]
    [InlineData("Production", "events", "available")]
    [InlineData("Development", "empty", "empty")]
    [InlineData("Development", "loading", "loading")]
    [InlineData("Development", "unavailable", "unavailable")]
    public async Task ReadOnlyCalendarReturnsAnAccountFreeSnapshot(string environment, string scenario, string state)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var now = new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.FromHours(10));
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--urls", "http://127.0.0.1:0",
                "--Integrations:Spotify:Provider", "Disabled", "--Playback:Provider", "Mock",
                "--Calendar:MockScenario", scenario],
            configureServices: services => services.AddSingleton<TimeProvider>(new CalendarScheduleTests.FixedClock(now)));
        await app.StartAsync(token);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        try
        {
            using var response = await client.GetAsync("/api/calendar", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal(state, snapshot.GetProperty("status").GetString());
            Assert.Equal("Australia/Melbourne", snapshot.GetProperty("displayTimeZone").GetString());
            Assert.Equal("2026-10-04", snapshot.GetProperty("date").GetString());
            Assert.Equal("2026-10-11", snapshot.GetProperty("endDateExclusive").GetString());
            var today = snapshot.GetProperty("today");
            var upcoming = snapshot.GetProperty("upcoming");

            if (state == "available")
            {
                Assert.Equal(2, today.GetArrayLength());
                Assert.Equal("allDay", today[0].GetProperty("kind").GetString());
                Assert.Equal("2026-10-04", today[0].GetProperty("startDate").GetString());
                Assert.Equal("2026-10-06", today[0].GetProperty("endDateExclusive").GetString());
                Assert.Equal("timed", today[1].GetProperty("kind").GetString());
                Assert.Equal("Asia/Tokyo", today[1].GetProperty("eventTimeZone").GetString());
                Assert.Equal("2026-10-04T13:00:00+11:00", today[1].GetProperty("start").GetString());
                Assert.Equal(today[1].GetProperty("id").GetString(), upcoming[0].GetProperty("id").GetString());
            }
            else
            {
                Assert.Equal(0, today.GetArrayLength());
                Assert.Equal(0, upcoming.GetArrayLength());
            }

            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
            {
                using var request = new HttpRequestMessage(method, "/api/calendar")
                    { Content = JsonContent.Create(new { title = "Sample event" }) };
                using var write = await client.SendAsync(request, token);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
            }
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", token);
            Assert.Equal("healthy", health.GetProperty("status").GetString());
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
