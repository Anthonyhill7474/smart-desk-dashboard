using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using SmartDeskDashboard.Api.Hardware;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class GlobalNavigationControlsTests
{
    private const string NavigationPath = "/api/navigation";

    [Theory]
    [InlineData("home", "device-settings", "spotify")]
    [InlineData("spotify", "home", "calendar")]
    [InlineData("calendar", "spotify", "weather")]
    [InlineData("weather", "calendar", "productivity")]
    [InlineData("productivity", "weather", "fitness")]
    [InlineData("fitness", "productivity", "investments")]
    [InlineData("investments", "fitness", "device-settings")]
    [InlineData("device-settings", "investments", "home")]
    public async Task GlobalMappingsWorkOnEveryPage(string start, string previous, string next)
    {
        var navigation = new DashboardNavigation();
        var dispatcher = new HardwareEventDispatcher(0, new GlobalNavigationControls(navigation));

        await AssertMapping(ButtonId.Button1, "home");
        await AssertMapping(ButtonId.Button2, next);
        await AssertMapping(ButtonId.Button3, previous);

        navigation.SelectPage(start);
        await dispatcher.DispatchAsync(new ButtonEvent(ButtonId.Button4, InputEdge.Pressed));
        await dispatcher.DispatchAsync(new ButtonEvent(ButtonId.Button5, InputEdge.Pressed));
        await dispatcher.DispatchAsync(new EncoderButtonEvent(InputEdge.Pressed));
        Assert.Equal(start, navigation.GetSnapshot().ActivePageId);

        async Task AssertMapping(ButtonId button, string destination)
        {
            navigation.SelectPage(start);
            await dispatcher.DispatchAsync(new ButtonEvent(button, InputEdge.Pressed));
            Assert.Equal(destination, navigation.GetSnapshot().ActivePageId);

            // Return to the start so even an erroneous repeat of Home is observable.
            navigation.SelectPage(start);
            await dispatcher.DispatchAsync(new ButtonEvent(button, InputEdge.Released));
            Assert.Equal(start, navigation.GetSnapshot().ActivePageId);
        }
    }

    [Fact]
    public async Task SimulatedButtonsNavigateThePageSelectedThroughTheTouchApi()
    {
        await using var app = Program.BuildApplication(
            ["--environment", "Development", "--Hardware:Provider", "Simulated", "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var simulator = Assert.IsType<SimulatedHardwareProvider>(app.Services.GetRequiredService<IHardwareProvider>());
        var dispatched = Channel.CreateUnbounded<ButtonEvent>();
        app.Services.GetRequiredService<HardwareEventDispatcher>().EventDispatched += input =>
        {
            if (input is ButtonEvent button)
                dispatched.Writer.TryWrite(button);
        };

        await app.StartAsync(token);
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            using var selection = await client.PutAsJsonAsync(NavigationPath, new { pageId = "productivity" }, token);
            Assert.Equal(HttpStatusCode.OK, selection.StatusCode);
            var initial = await selection.Content.ReadFromJsonAsync<NavigationSnapshot>(token);
            Assert.Equal("productivity", initial?.ActivePageId);

            await AssertInput(ButtonId.Button1, InputEdge.Pressed, "home");
            await AssertInput(ButtonId.Button1, InputEdge.Released, "home");
            await AssertInput(ButtonId.Button2, InputEdge.Pressed, "spotify");
            await AssertInput(ButtonId.Button2, InputEdge.Released, "spotify");
            await AssertInput(ButtonId.Button3, InputEdge.Pressed, "home");
            await AssertInput(ButtonId.Button3, InputEdge.Released, "home");
            await AssertInput(ButtonId.Button3, InputEdge.Pressed, "device-settings");
            await AssertInput(ButtonId.Button3, InputEdge.Released, "device-settings");
            await AssertInput(ButtonId.Button2, InputEdge.Pressed, "home");
            await AssertInput(ButtonId.Button2, InputEdge.Released, "home");

            async Task AssertInput(ButtonId button, InputEdge edge, string expectedPage)
            {
                var input = new ButtonEvent(button, edge);
                Assert.True(simulator.TryPublishInput(input));
                Assert.Same(input, await dispatched.Reader.ReadAsync(token));
                var snapshot = await client.GetFromJsonAsync<NavigationSnapshot>(NavigationPath, token);
                Assert.Equal(expectedPage, snapshot?.ActivePageId);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData("Development", HttpStatusCode.OK)]
    [InlineData("Production", HttpStatusCode.NotFound)]
    public async Task OnlyDevelopmentExposesTheGlobalMappingTable(string environment, HttpStatusCode status)
    {
        await using var app = Program.BuildApplication(["--environment", environment, "--urls", "http://127.0.0.1:0"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await app.StartAsync(token);
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            using var response = await client.GetAsync("/api/diagnostics/control-mappings", token);
            Assert.Equal(status, response.StatusCode);

            if (status == HttpStatusCode.OK)
            {
                var mappings = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal<(int Button, string? Action)>([(1, "Home"), (2, "Next"), (3, "Previous")], mappings.EnumerateArray()
                    .Select(mapping => (mapping.GetProperty("button").GetInt32(), mapping.GetProperty("action").GetString())));
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
