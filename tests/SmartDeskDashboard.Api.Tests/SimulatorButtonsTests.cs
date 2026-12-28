using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class SimulatorButtonsTests
{
    private const string ButtonPath = "/api/simulator/buttons";

    [Fact]
    public async Task OnlyValidButtonEdgesReachTheDispatcherThroughTheSimulatedProvider()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());
        var dispatched = Channel.CreateUnbounded<HardwareEvent>();
        app.Services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input =>
        {
            if (input is not HardwareAvailabilityChanged)
                dispatched.Writer.TryWrite(input);
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(app);

        using var capability = await client.GetAsync(ButtonPath, token);
        Assert.Equal(HttpStatusCode.NoContent, capability.StatusCode);
        Assert.True(capability.Headers.CacheControl?.NoStore);

        foreach (var invalid in new object[]
        {
            new { button = 0, edge = "Pressed" },
            new { button = 6, edge = "Released" },
            new { button = "1", edge = "Pressed" },
            new { button = 1, edge = "Held" },
            new { button = 1, edge = "0" },
            new { button = 1, edge = 0 },
            new { button = 1 },
            new { edge = "Pressed" }
        })
        {
            using var rejection = await client.PostAsJsonAsync(ButtonPath, invalid, token);
            Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
            Assert.Equal("application/problem+json", rejection.Content.Headers.ContentType?.MediaType);
        }

        // The first valid input follows every invalid request in the provider's FIFO order.
        foreach (var button in Enum.GetValues<ButtonId>())
        foreach (var edge in Enum.GetValues<InputEdge>())
        {
            using var response = await client.PostAsJsonAsync(ButtonPath, new { button = (int)button, edge = edge.ToString() }, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new ButtonEvent(button, edge), await dispatched.Reader.ReadAsync(token));
        }

        Assert.False(dispatched.Reader.TryRead(out _));
        await app.StopAsync(token);
    }

    [Theory]
    [InlineData("Production", "Simulated")]
    [InlineData("Development", "Unavailable")]
    public async Task HostWithoutSimulatorExposesNeitherPanelCapabilityNorInjection(string environment, string provider)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--Hardware:Provider", provider, "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(app);

        using var capability = await client.GetAsync(ButtonPath, token);
        Assert.Equal(HttpStatusCode.NotFound, capability.StatusCode);
        using var injection = await client.PostAsJsonAsync(ButtonPath, new { button = 1, edge = "Pressed" }, token);
        Assert.Equal(HttpStatusCode.NotFound, injection.StatusCode);
        await app.StopAsync(token);
    }

    private static HttpClient CreateClient(WebApplication app) =>
        new(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
}
