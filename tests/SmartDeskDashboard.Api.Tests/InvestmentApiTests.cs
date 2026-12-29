using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class InvestmentApiTests
{
    [Theory]
    [InlineData("Development", null, "available", "SYNTHETF,SYNTHEQ")]
    [InlineData("Production", " syntheq, SYNTHETF ", "available", "SYNTHEQ,SYNTHETF")]
    [InlineData("Production", " ", "empty", "")]
    [InlineData("Development", "SYNTHETF,UNKNOWN", "invalidConfiguration", "")]
    public async Task ServesReadOnlySyntheticWatchlist(
        string environment, string? watchlist, string status, string expectedSymbols)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        string[] args =
        [
            "--environment", environment, "--urls", "http://127.0.0.1:0",
            "--Integrations:Spotify:Provider", "Disabled", "--Playback:Provider", "Mock"
        ];
        if (watchlist is not null)
            args = [..args, $"--Investments:Watchlist={watchlist}"];
        await using var app = Program.BuildApplication(args);
        await app.StartAsync(token);
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            using var response = await client.GetAsync("/api/investments", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>(token);
            Assert.Equal(status, snapshot.GetProperty("status").GetString());
            Assert.Equal("synthetic", snapshot.GetProperty("source").GetString());
            Assert.Equal("2026-03-11T04:00:00+00:00", snapshot.GetProperty("asOf").GetString());
            Assert.Equal(new[] { "asOf", "instruments", "source", "status" },
                snapshot.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

            var instruments = snapshot.GetProperty("instruments").EnumerateArray().ToArray();
            Assert.Equal(expectedSymbols, string.Join(',', instruments.Select(item => item.GetProperty("symbol").GetString())));
            if (status == "available")
            {
                var etf = Assert.Single(instruments, item => item.GetProperty("symbol").GetString() == "SYNTHETF");
                Assert.Equal("AUD", etf.GetProperty("currency").GetString());
                Assert.Equal("open", etf.GetProperty("marketStatus").GetString());
                Assert.Equal(JsonValueKind.Null, etf.GetProperty("history")[1].GetProperty("close").ValueKind);
                var quote = etf.GetProperty("quote");
                Assert.Equal("2026-03-11T03:45:00+00:00", quote.GetProperty("quotedAt").GetString());
                Assert.True(quote.GetProperty("isDelayed").GetBoolean());
                Assert.Equal(2.50m, quote.GetProperty("dailyChangePercent").GetDecimal());
            }

            using var write = await client.PostAsJsonAsync("/api/investments", new { symbol = "SYNTHEQ" }, token);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health", token);
            Assert.Equal("healthy", health.GetProperty("status").GetString());
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
