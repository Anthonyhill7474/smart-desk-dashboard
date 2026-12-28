using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class FocusTimerApiTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task FocusTimerApiSharesStateWithoutHardware(string environment)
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
            await VerifyFocusTimerApi(client, timeout.Token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    internal static async Task VerifyFocusTimerApi(HttpClient client, CancellationToken cancellationToken)
    {
        const string path = "/api/focus-timer";
        using var initialResponse = await client.GetAsync(path, cancellationToken);
        Assert.True(initialResponse.Headers.CacheControl?.NoStore);
        var initial = await ReadSnapshot(initialResponse);
        Assert.Equal(new FocusTimerSnapshot(0, FocusTimerStatus.Idle, 1_500, 1_500_000), initial);

        foreach (var input in new[] { "{}", """{"durationSeconds":0}""", """{"durationSeconds":-1}""",
            """{"durationSeconds":1.5}""", """{"durationSeconds":"5"}""", """{"durationSeconds":2147483648}""" })
        {
            using var json = new StringContent(input, Encoding.UTF8, "application/json");
            using var invalid = await client.PutAsync(path + "/duration", json, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);
        }

        using var unchanged = await client.GetAsync(path, cancellationToken);
        Assert.Equal(initial, await ReadSnapshot(unchanged));
        using var configured = await client.PutAsJsonAsync(path + "/duration", new { durationSeconds = 60 },
            cancellationToken);
        Assert.Equal(initial with { DurationSeconds = 60, RemainingMs = 60_000 }, await ReadSnapshot(configured));
        var started = await Act("start");
        Assert.Equal(new FocusTimerSnapshot(1, FocusTimerStatus.Running, 60, 60_000), started);
        using var conflict = await client.PutAsJsonAsync(path + "/duration", new { durationSeconds = 120 },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var paused = await Act("pause");
        Assert.Equal(FocusTimerStatus.Paused, paused.Status);
        using var pausedResponse = await client.GetAsync(path, cancellationToken);
        Assert.Equal(paused, await ReadSnapshot(pausedResponse));
        Assert.Equal(paused with { Status = FocusTimerStatus.Running }, await Act("resume"));
        Assert.Equal(started with { Status = FocusTimerStatus.Idle }, await Act("reset"));

        using var unknown = await client.PostAsync(path + "/unknown", null, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        async Task<FocusTimerSnapshot> Act(string action)
        {
            using var response = await client.PostAsync($"{path}/{action}", null, cancellationToken);
            return await ReadSnapshot(response);
        }

        async Task<FocusTimerSnapshot> ReadSnapshot(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var snapshot = Assert.IsType<FocusTimerSnapshot>(
                await response.Content.ReadFromJsonAsync<FocusTimerSnapshot>(cancellationToken));
            Assert.InRange(snapshot.RemainingMs, 0, snapshot.DurationSeconds * 1_000L);
            return snapshot;
        }
    }
}
