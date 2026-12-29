using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal static class LocalTaskEndpoints
{
    internal static void MapLocalTasks(this WebApplication app)
    {
        var tasksApi = app.MapGroup("/api/tasks");
        tasksApi.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (TaskStorageCorruptedException)
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return Results.Problem(
                    type: "urn:smart-desk-dashboard:problem:task-storage-corrupted",
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Task storage is corrupted",
                    detail: "Stop the backend and back up tasks.json before repairing it or restoring a valid backup. Restart the backend and retry.");
            }
        });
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
        tasksApi.MapGet("/priorities", (LocalTaskStore store, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return store.ListPriorities();
        });
        tasksApi.MapPut("/priorities/{date}/{id:guid}", (DateOnly date, Guid id, LocalTaskStore store, HttpContext context) =>
            UpdatePriority(date, id, true, store, context));
        tasksApi.MapDelete("/priorities/{date}/{id:guid}", (DateOnly date, Guid id, LocalTaskStore store, HttpContext context) =>
            UpdatePriority(date, id, false, store, context));
    }

    private static IResult UpdatePriority(DateOnly date, Guid id, bool assigned, LocalTaskStore store, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        return store.SetPriority(date, id, assigned, out var snapshot) switch
        {
            PriorityUpdate.Saved => Results.Ok(snapshot),
            PriorityUpdate.MissingTask => Results.NotFound(),
            PriorityUpdate.CompletedTask => Results.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "The task is already complete"),
            PriorityUpdate.DayChanged => Results.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "The priority date has changed"),
            _ => throw new InvalidOperationException("Unexpected priority update result.")
        };
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TaskInput(string? Title);
}
