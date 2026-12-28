using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class SimulatorInputTests
{
    private const string ButtonPath = "/api/simulator/buttons";
    private const string EncoderPath = "/api/simulator/encoder";
    private const string AvailabilityPath = "/api/simulator/availability";

    [Fact]
    public async Task AvailabilityRejectsOfflineInputAndPreservesTouchNavigation()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        var dispatched = Channel.CreateUnbounded<HardwareEvent>();
        app.Services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input => dispatched.Writer.TryWrite(input);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        using var client = CreateClient(app);
        Assert.Equal(new HardwareAvailabilityChanged(true), await dispatched.Reader.ReadAsync(token));

        foreach (var invalid in new object[] { new { }, new { isAvailable = "false" }, new { isAvailable = false, extra = true } })
        {
            using var response = await client.PutAsJsonAsync(AvailabilityPath, invalid, token);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var disconnect = await client.PutAsJsonAsync(AvailabilityPath, new { isAvailable = false }, token);
        Assert.Equal(HttpStatusCode.NoContent, disconnect.StatusCode);
        Assert.Equal(new HardwareAvailabilityChanged(false), await dispatched.Reader.ReadAsync(token));
        using var duplicate = await client.PutAsJsonAsync(AvailabilityPath, new { isAvailable = false }, token);
        Assert.Equal(HttpStatusCode.NoContent, duplicate.StatusCode);

        using var offlineButton = await client.PostAsJsonAsync(ButtonPath, new { button = 2, edge = "Pressed" }, token);
        using var offlineEncoder = await client.PostAsJsonAsync(EncoderPath, new { action = "Click" }, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, offlineButton.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, offlineEncoder.StatusCode);
        using var touch = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
        Assert.Equal(HttpStatusCode.OK, touch.StatusCode);
        Assert.Equal(new DashboardSnapshot("productivity", false, 3),
            await client.GetFromJsonAsync<DashboardSnapshot>("/api/dashboard/state", token));

        using var reconnect = await client.PutAsJsonAsync(AvailabilityPath, new { isAvailable = true }, token);
        Assert.Equal(HttpStatusCode.NoContent, reconnect.StatusCode);
        Assert.Equal(new HardwareAvailabilityChanged(true), await dispatched.Reader.ReadAsync(token));
        using var onlineButton = await client.PostAsJsonAsync(ButtonPath, new { button = 2, edge = "Pressed" }, token);
        using var onlineEncoder = await client.PostAsJsonAsync(EncoderPath, new { action = "Click" }, token);
        Assert.Equal(HttpStatusCode.NoContent, onlineButton.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, onlineEncoder.StatusCode);
        Assert.Equal(new ButtonEvent(ButtonId.Button2, InputEdge.Pressed), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new EncoderButtonEvent(InputEdge.Pressed), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new EncoderButtonEvent(InputEdge.Released), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new DashboardSnapshot("device-settings", true, 5),
            await client.GetFromJsonAsync<DashboardSnapshot>("/api/dashboard/state", token));
        Assert.False(dispatched.Reader.TryRead(out _));
        await app.StopAsync(token);
    }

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

    [Fact]
    public async Task OnlyValidEncoderActionsReachTheDispatcherThroughTheSimulatedProvider()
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

        foreach (var invalid in new object[]
        {
            new { action = "clockwise" },
            new { action = "Rotate" },
            new { action = "Pressed" },
            new { action = "0" },
            new { action = 0 },
            new { action = (string?)null },
            new { direction = "CounterClockwise" },
            new { action = "Click", edge = "Released" },
            new { action = "Clockwise", steps = 2 }
        })
        {
            using var rejection = await client.PostAsJsonAsync(EncoderPath, invalid, token);
            Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
            Assert.Equal("application/problem+json", rejection.Content.Headers.ContentType?.MediaType);
        }

        // The valid requests follow every rejection in the same provider queue.
        var rotations = new[] { EncoderDirection.Clockwise, EncoderDirection.CounterClockwise, EncoderDirection.Clockwise };
        foreach (var direction in rotations)
        {
            using var response = await client.PostAsJsonAsync(EncoderPath, new { action = direction.ToString() }, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        using var click = await client.PostAsJsonAsync(EncoderPath, new { action = "Click" }, token);
        Assert.Equal(HttpStatusCode.NoContent, click.StatusCode);
        using var next = await client.PostAsJsonAsync(EncoderPath, new { action = "CounterClockwise" }, token);
        Assert.Equal(HttpStatusCode.NoContent, next.StatusCode);

        foreach (var direction in rotations)
            Assert.Equal(new EncoderRotationEvent(direction), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new EncoderButtonEvent(InputEdge.Pressed), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new EncoderButtonEvent(InputEdge.Released), await dispatched.Reader.ReadAsync(token));
        Assert.Equal(new EncoderRotationEvent(EncoderDirection.CounterClockwise), await dispatched.Reader.ReadAsync(token));

        await app.StopAsync(token);
        Assert.False(dispatched.Reader.TryRead(out _));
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
        using var encoder = await client.PostAsJsonAsync(EncoderPath, new { action = "Click" }, token);
        Assert.Equal(HttpStatusCode.NotFound, encoder.StatusCode);
        using var availability = await client.PutAsJsonAsync(AvailabilityPath, new { isAvailable = false }, token);
        Assert.Equal(HttpStatusCode.NotFound, availability.StatusCode);
        await app.StopAsync(token);
    }

    private static HttpClient CreateClient(WebApplication app) =>
        new(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
}
