using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal static class LocalTaskEndpoints
{
    internal static void MapLocalTasks(this WebApplication app)
    {
        var tasksApi = app.MapGroup("/api/tasks");
        tasksApi.MapGet("", (LocalTaskStore store, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return store.List();
        });
        tasksApi.MapPost("", (TaskInput input, LocalTaskStore store) =>
            string.IsNullOrWhiteSpace(input.Title)
                ? Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Task title is required")
                : Results.Created((string?)null, store.Create(input.Title)));
        tasksApi.MapPut("/{id:guid}/complete", (Guid id, LocalTaskStore store) =>
            store.Complete(id) is { } task ? Results.Ok(task) : Results.NotFound());
        tasksApi.MapDelete("/{id:guid}", (Guid id, LocalTaskStore store) =>
            store.Remove(id) ? Results.NoContent() : Results.NotFound());
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TaskInput(string? Title);
}
