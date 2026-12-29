using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SmartDeskDashboard.Api;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class LocalTaskApiTests
{
    private const string Path = "/api/tasks";

    [Fact]
    public async Task PriorityApiUpdatesExistingTasksAndPersistsAcrossHosts()
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var clock = new CalendarScheduleTests.FixedClock(new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero));
        try
        {
            var id = await WithHost(async client =>
            {
                var tasks = await CreateCompleteAndRemoveTasks(client, token);
                var priorities = await ReadPriorities(client, token);
                Assert.Empty(priorities.Priorities);
                Assert.Equal(tasks[0], Assert.Single(priorities.AvailableTasks));
                using var dayChanged = await client.PutAsync($"{Path}/priorities/2026-12-28/{tasks[0].Id}", null, token);
                AssertProblem(dayChanged, HttpStatusCode.Conflict);
                using var completed = await client.PutAsync($"{Path}/priorities/{priorities.Date:yyyy-MM-dd}/{tasks[1].Id}", null, token);
                AssertProblem(completed, HttpStatusCode.Conflict);
                using var missing = await client.PutAsync($"{Path}/priorities/{priorities.Date:yyyy-MM-dd}/{Guid.NewGuid()}", null, token);
                AssertProblem(missing, HttpStatusCode.NotFound);

                using var added = await client.PutAsync($"{Path}/priorities/{priorities.Date:yyyy-MM-dd}/{tasks[0].Id}", null, token);
                added.EnsureSuccessStatusCode();
                Assert.True(added.Headers.CacheControl?.NoStore);
                var updated = Assert.IsType<DailyPriorities>(await added.Content.ReadFromJsonAsync<DailyPriorities>(token));
                Assert.Equal(tasks[0].Id, Assert.Single(updated.Priorities).Id);
                using var complete = await client.PutAsync($"{Path}/{tasks[0].Id}/complete", null, token);
                complete.EnsureSuccessStatusCode();
                return tasks[0].Id;
            });

            await WithHost(async client =>
            {
                var restored = await ReadPriorities(client, token);
                var priority = Assert.Single(restored.Priorities);
                Assert.Equal(id, priority.Id);
                Assert.True(priority.IsCompleted);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    using var removed = await client.DeleteAsync($"{Path}/priorities/{restored.Date:yyyy-MM-dd}/{id}", token);
                    removed.EnsureSuccessStatusCode();
                    Assert.Empty(Assert.IsType<DailyPriorities>(
                        await removed.Content.ReadFromJsonAsync<DailyPriorities>(token)).Priorities);
                }
                Assert.Contains(await List(client, token), task => task.Id == id && task.IsCompleted);
                return true;
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Task<T> WithHost<T>(Func<HttpClient, Task<T>> verify) =>
            RunWithHost("Development", directory, token, verify, clock);
    }

    private static async Task<DailyPriorities> ReadPriorities(HttpClient client, CancellationToken token)
    {
        using var response = await client.GetAsync($"{Path}/priorities", token);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        return Assert.IsType<DailyPriorities>(await response.Content.ReadFromJsonAsync<DailyPriorities>(token));
    }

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

        Task<T> WithHost<T>(Func<HttpClient, Task<T>> verify) =>
            RunWithHost(environment, directory, timeout.Token, verify);
    }

    [Theory]
    [InlineData("Development", "[")]
    [InlineData("Production", "{}")]
    public async Task CorruptStorageCanBeRecoveredAcrossHosts(string environment, string corruptJson)
    {
        var directory = Directory.CreateTempSubdirectory("smart-desk-tasks-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var taskFile = System.IO.Path.Combine(directory.FullName, "tasks.json");
        var validBackup = System.IO.Path.Combine(directory.FullName, "tasks.valid.json");
        var corruptBackup = System.IO.Path.Combine(directory.FullName, "tasks.corrupted.json");
        try
        {
            var expected = await RunWithHost(environment, directory, token,
                client => CreateCompleteAndRemoveTasks(client, token));
            File.Copy(taskFile, validBackup);
            var original = Encoding.UTF8.GetBytes($"  {corruptJson}\r\n");
            await File.WriteAllBytesAsync(taskFile, original, token);

            await RunWithHost(environment, directory, token, async client =>
            {
                var id = expected[0].Id;
                await AssertCorruption(client.GetAsync(Path, token));
                await AssertCorruption(client.GetAsync($"{Path}/priorities", token));
                await AssertCorruption(client.PutAsync($"{Path}/priorities/2026-12-29/{id}", null, token));
                await AssertCorruption(client.DeleteAsync($"{Path}/priorities/2026-12-29/{id}", token));
                await AssertCorruption(client.PostAsJsonAsync(Path, new { title = "New task" }, token));
                await AssertCorruption(client.PutAsync($"{Path}/{id}/complete", null, token));
                await AssertCorruption(client.DeleteAsync($"{Path}/{id}", token));

                Assert.Equal("healthy", (await client.GetFromJsonAsync<JsonElement>("/api/health", token))
                    .GetProperty("status").GetString());
                using var navigation = await client.PutAsJsonAsync("/api/navigation", new { pageId = "productivity" }, token);
                navigation.EnsureSuccessStatusCode();
                Assert.Equal("productivity", (await navigation.Content.ReadFromJsonAsync<JsonElement>(token))
                    .GetProperty("activePageId").GetString());
                using var playback = await client.PostAsync("/api/playback/play", null, token);
                playback.EnsureSuccessStatusCode();
                Assert.True((await playback.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("isPlaying").GetBoolean());
                using var timer = await client.PostAsync("/api/focus-timer/start", null, token);
                timer.EnsureSuccessStatusCode();
                Assert.Equal("Running", (await timer.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("status").GetString());
                return true;
            });

            File.Copy(taskFile, corruptBackup);
            File.Copy(validBackup, taskFile, overwrite: true);
            await RunWithHost(environment, directory, token, async client =>
            {
                await VerifyRestoredTasks(client, expected, token);
                return true;
            });
            Assert.Equal(original, await File.ReadAllBytesAsync(corruptBackup, token));

            async Task AssertCorruption(Task<HttpResponseMessage> request)
            {
                using var response = await request;
                AssertProblem(response, HttpStatusCode.ServiceUnavailable);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>(token);
                Assert.Equal(503, problem.GetProperty("status").GetInt32());
                Assert.Equal("urn:smart-desk-dashboard:problem:task-storage-corrupted", problem.GetProperty("type").GetString());
                Assert.Equal("Task storage is corrupted", problem.GetProperty("title").GetString());
                Assert.Contains("back up tasks.json", problem.GetProperty("detail").GetString());
                Assert.Equal(original, await File.ReadAllBytesAsync(taskFile, token));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<T> RunWithHost<T>(string environment, DirectoryInfo directory, CancellationToken token,
        Func<HttpClient, Task<T>> verify, TimeProvider? clock = null)
    {
        await using var app = Program.BuildApplication(
            ["--environment", environment, "--urls", "http://127.0.0.1:0",
                "--Tasks:DataDirectory", directory.FullName],
            configureServices: clock is null ? null : services => services.AddSingleton(clock));
        await app.StartAsync(token);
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
