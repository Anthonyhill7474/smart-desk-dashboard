using System.Net;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class HostResponseTests
{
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
