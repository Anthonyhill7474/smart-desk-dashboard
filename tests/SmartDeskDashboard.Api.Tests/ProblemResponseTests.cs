using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class ProblemResponseTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task MalformedJsonReturnsBadRequestProblem(string environment)
    {
        await using var app = BuildApplication(environment);
        app.MapPost("/api/test/payload", (JsonElement payload) => payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/test/payload")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };

        var problem = await SendForProblemAsync(app, request, HttpStatusCode.BadRequest);
        Assert.Equal("Bad Request", problem.GetProperty("title").GetString());
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task UnhandledExceptionReturnsSanitisedServerErrorProblem(string environment)
    {
        const string exceptionMessage = "Controlled internal error";
        await using var app = BuildApplication(environment);
        app.MapGet("/api/test/failure", () => ThrowControlledError());
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test/failure");

        var body = await SendForProblemAsync(app, request, HttpStatusCode.InternalServerError);
        Assert.False(body.TryGetProperty("detail", out _));
        Assert.DoesNotContain(exceptionMessage, body.GetRawText());
        Assert.DoesNotContain(nameof(InvalidOperationException), body.GetRawText());
        Assert.DoesNotContain(nameof(ThrowControlledError), body.GetRawText());

        static string ThrowControlledError() => throw new InvalidOperationException(exceptionMessage);
    }

    [Fact]
    public async Task UnmappedApiRouteReturnsNotFoundProblem()
    {
        await using var app = BuildApplication("Production");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/missing");

        var problem = await SendForProblemAsync(app, request, HttpStatusCode.NotFound);
        Assert.Equal("Not Found", problem.GetProperty("title").GetString());
    }

    private static WebApplication BuildApplication(string environment) =>
        Program.BuildApplication(["--environment", environment, "--urls", "http://127.0.0.1:0"]);

    private static async Task<JsonElement> SendForProblemAsync(
        WebApplication app, HttpRequestMessage request, HttpStatusCode expectedStatus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);

        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls))
            };
            using var response = await client.SendAsync(request, timeout.Token);

            Assert.Equal(expectedStatus, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token);
            var problem = document.RootElement;
            Assert.Equal((int)expectedStatus, problem.GetProperty("status").GetInt32());
            Assert.True(Uri.TryCreate(problem.GetProperty("type").GetString(), UriKind.Absolute, out _));
            return problem.Clone();
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
