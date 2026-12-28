using System.Net;
using System.Text.Json;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HostResponseTests
{
    [Fact]
    public async Task GetHealthReturnsHealthyJson()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);

        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            using var response = await client.GetAsync("/api/health", timeout.Token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var payload = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token);
            Assert.Equal("healthy", payload.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task GetUnmappedRootReturnsNotFound()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Production", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);

        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            using var response = await client.GetAsync("/", timeout.Token);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
