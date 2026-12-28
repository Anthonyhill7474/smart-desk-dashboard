using System.Net;
using System.Net.Http.Json;
using System.Text;
using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class LocalTaskApiTests
{
    private const string Path = "/api/tasks";

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task TasksCanBeManagedAndPersistAcrossHosts(string environment)
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var expected = await WithHost(client => CreateCompleteAndRemoveTasks(client, timeout.Token));
            await WithHost(async client =>
            {
                await VerifyRestoredTasks(client, expected, timeout.Token);
                return true;
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        async Task<T> WithHost<T>(Func<HttpClient, Task<T>> verify)
        {
            await using var app = Program.BuildApplication(
                ["--environment", environment, "--urls", "http://127.0.0.1:0",
                    "--Tasks:DataDirectory", directory.FullName]);
            await app.StartAsync(timeout.Token);
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
                {
                    BaseAddress = new Uri(Assert.Single(app.Urls))
                };
                return await verify(client);
            }
            finally
            {
                await app.StopAsync();
            }
        }
    }

    internal static async Task<LocalTask[]> CreateCompleteAndRemoveTasks(HttpClient client, CancellationToken token)
    {
        Assert.Empty(await List(client, token));

        var pending = await Create("  Water the plants  ");
        var toComplete = await Create("Tidy the desk");
        var toRemove = await Create("Old task");
        Assert.Equal("Water the plants", pending.Title);
        Assert.Equal(new[] { pending, toComplete, toRemove }, await List(client, token));

        foreach (var input in new[] { "{}", """{"title":null}""", """{"title":""}""", """{"title":" \t "}""" })
        {
            using var body = new StringContent(input, Encoding.UTF8, "application/json");
            using var invalid = await client.PostAsync(Path, body, token);
            AssertProblem(invalid, HttpStatusCode.BadRequest);
            Assert.Equal(new[] { pending, toComplete, toRemove }, await List(client, token));
        }

        var completed = toComplete with { IsCompleted = true };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await client.PutAsync($"{Path}/{toComplete.Id}/complete", null, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(completed, await response.Content.ReadFromJsonAsync<LocalTask>(token));
        }

        using var removed = await client.DeleteAsync($"{Path}/{toRemove.Id}", token);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var missing = await client.DeleteAsync($"{Path}/{toRemove.Id}", token);
        AssertProblem(missing, HttpStatusCode.NotFound);
        using var missingCompletion = await client.PutAsync($"{Path}/{toRemove.Id}/complete", null, token);
        AssertProblem(missingCompletion, HttpStatusCode.NotFound);

        LocalTask[] expected = [pending, completed];
        Assert.Equal(expected, await List(client, token));
        return expected;

        async Task<LocalTask> Create(string title)
        {
            using var response = await client.PostAsJsonAsync(Path, new { title }, token);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var task = Assert.IsType<LocalTask>(await response.Content.ReadFromJsonAsync<LocalTask>(token));
            Assert.NotEqual(Guid.Empty, task.Id);
            Assert.False(task.IsCompleted);
            return task;
        }
    }

    internal static async Task VerifyRestoredTasks(HttpClient client, LocalTask[] expected, CancellationToken token)
    {
        Assert.Equal(expected, await List(client, token));
    }

    private static async Task<LocalTask[]> List(HttpClient client, CancellationToken token)
    {
        using var response = await client.GetAsync(Path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return Assert.IsType<LocalTask[]>(await response.Content.ReadFromJsonAsync<LocalTask[]>(token));
    }

    private static void AssertProblem(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
