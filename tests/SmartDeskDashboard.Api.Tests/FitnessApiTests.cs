using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class FitnessApiTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task ServesOnlyReadOnlySyntheticData(string environment)
    {
        var data = Directory.CreateTempSubdirectory("smart-desk-fitness-fixtures-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            var logs = new FitnessLogCapture();
            await using var app = Program.BuildApplication(
                ["--environment", environment, "--urls", "http://127.0.0.1:0",
                    "--Integrations:Spotify:Provider", "Disabled", "--Playback:Provider", "Mock",
                    "--Tasks:DataDirectory", data.FullName, "--Preferences:DataDirectory", data.FullName],
                configureServices: services => services.AddLogging(logging =>
                    logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
            await app.StartAsync(token);
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
                {
                    BaseAddress = new Uri(Assert.Single(app.Urls))
                };
                using var response = await client.GetAsync("/api/fitness", token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var snapshot = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal("available", snapshot.GetProperty("status").GetString());
                Assert.Equal("2026-03-06", snapshot.GetProperty("bodyweight")[0].GetProperty("date").GetString());
                Assert.Equal(73.5m, snapshot.GetProperty("weeklyBodyweight")[0].GetProperty("averageKilograms").GetDecimal());
                Assert.Equal(1160m, snapshot.GetProperty("dailyNutrition")[0].GetProperty("caloriesKcal").GetDecimal());
                Assert.Equal("Fixture mobility", snapshot.GetProperty("trainingSessions")[0].GetProperty("name").GetString());
                Assert.Equal(2, snapshot.GetProperty("weeklyTraining")[1].GetProperty("sessionCount").GetInt32());
                Assert.Equal(0, snapshot.GetProperty("issues").GetArrayLength());
                Assert.Equal(new[] { "bodyweight", "dailyNutrition", "issues", "status", "trainingSessions",
                    "weeklyBodyweight", "weeklyTraining" },
                    snapshot.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

                using var write = await client.PostAsJsonAsync("/api/fitness", new { kilograms = 77 }, token);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
                var health = await client.GetFromJsonAsync<JsonElement>("/api/health", token);
                Assert.Equal("healthy", health.GetProperty("status").GetString());
                Assert.Contains(logs.Messages, message => message.Contains("/api/fitness", StringComparison.Ordinal));
                foreach (var privateValue in new[] { "Fixture weights", "Fixture intake", "Fixture sessions",
                    "Fixture mobility", "Measured on", "2026-03-06", "\"weeklyBodyweight\"" })
                {
                    Assert.DoesNotContain(logs.Messages, message => message.Contains(privateValue, StringComparison.Ordinal));
                }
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

    private sealed class FitnessLogCapture : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Sink(Messages);
        public void Dispose() { }

        private sealed class Sink(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception) + exception);
        }
    }
}
