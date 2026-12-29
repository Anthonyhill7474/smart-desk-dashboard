using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class StartupConfigurationTests
{
    [Fact]
    public async Task BuildApplicationUsesTheSuppliedHostingUrl()
    {
        const string url = "http://127.0.0.1:0";
        await using var app = Program.BuildApplication(["--environment", "Production", "--urls", url]);

        Assert.Equal(url, app.Configuration["urls"]);
    }
}
