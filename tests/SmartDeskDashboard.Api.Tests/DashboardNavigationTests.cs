using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class DashboardNavigationTests
{
    private static readonly string[] PageIds = ["home", "spotify", "calendar", "weather", "productivity", "fitness", "investments", "device-settings"];

    [Fact]
    public void StartsAtHomeAndMovesThroughTheRegisteredOrderInBothDirections()
    {
        var navigation = new DashboardNavigation();
        var startup = navigation.GetSnapshot();
        Assert.Equal("home", startup.ActivePageId);
        Assert.Equal(PageIds, startup.Pages.Select(page => page.Id));
        Assert.Equal(new[] { "Home", "Spotify", "Calendar", "Weather", "Productivity", "Fitness", "Investments", "Device Settings" },
            startup.Pages.Select(page => page.Label));

        foreach (var expected in PageIds.Skip(1).Append(PageIds[0]))
        {
            Assert.Equal(expected, navigation.GoNext().ActivePageId);
        }

        foreach (var expected in PageIds.Reverse())
        {
            Assert.Equal(expected, navigation.GoPrevious().ActivePageId);
        }
    }

    [Theory]
    [InlineData("spotify")]
    [InlineData("calendar")]
    [InlineData("weather")]
    [InlineData("productivity")]
    [InlineData("fitness")]
    [InlineData("investments")]
    [InlineData("device-settings")]
    public void CanReturnHomeFromAnyOtherPage(string pageId)
    {
        var navigation = new DashboardNavigation();
        Assert.Equal(pageId, navigation.SelectPage(pageId)?.ActivePageId);
        Assert.Equal("home", navigation.GoHome().ActivePageId);
        Assert.Equal("home", navigation.GetSnapshot().ActivePageId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("Spotify")]
    public void RejectsUnknownIdsAndKeepsTheActivePage(string? pageId)
    {
        var navigation = new DashboardNavigation();
        navigation.GoNext();

        Assert.Null(navigation.SelectPage(pageId));
        Assert.Equal("spotify", navigation.GetSnapshot().ActivePageId);
    }

    [Fact]
    public async Task TouchRequestsAndBackendActionsUseTheSameActivePage()
    {
        const string path = "/api/navigation";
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

            using var initial = await client.GetAsync(path, timeout.Token);
            Assert.True(initial.Headers.CacheControl?.NoStore);
            var snapshot = await ReadSnapshot(initial);
            Assert.Equal("home", snapshot.ActivePageId);
            Assert.Equal(PageIds, snapshot.Pages.Select(page => page.Id));

            foreach (var pageId in PageIds.Reverse())
            {
                using var response = await client.PutAsJsonAsync(path, new { pageId }, timeout.Token);
                Assert.Equal(pageId, (await ReadSnapshot(response)).ActivePageId);
                Assert.Equal(pageId, app.Services.GetRequiredService<DashboardNavigation>()
                    .GetSnapshot().ActivePageId);
            }

            var navigation = app.Services.GetRequiredService<DashboardNavigation>();
            navigation.GoPrevious();
            using var invalid = await client.PutAsJsonAsync(path, new { pageId = "unknown" }, timeout.Token);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);

            using var current = await client.GetAsync(path, timeout.Token);
            Assert.Equal("device-settings", (await ReadSnapshot(current)).ActivePageId);
        }
        finally
        {
            await app.StopAsync();
        }

        async Task<NavigationSnapshot> ReadSnapshot(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<NavigationSnapshot>(
                await response.Content.ReadFromJsonAsync<NavigationSnapshot>(timeout.Token));
        }
    }
}
