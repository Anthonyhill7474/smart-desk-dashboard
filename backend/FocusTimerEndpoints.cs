using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

internal static class FocusTimerEndpoints
{
    internal static void MapFocusTimer(this WebApplication app)
    {
        var timerApi = app.MapGroup("/api/focus-timer");
        timerApi.MapGet("", (FocusTimer timer, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return timer.GetSnapshot();
        });
        timerApi.MapPost("/{action}", (string action, FocusTimer timer) => action switch
        {
            "start" => Results.Ok(timer.Apply(FocusTimerAction.Start)),
            "pause" => Results.Ok(timer.Apply(FocusTimerAction.Pause)),
            "resume" => Results.Ok(timer.Apply(FocusTimerAction.Resume)),
            "reset" => Results.Ok(timer.Apply(FocusTimerAction.Reset)),
            _ => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown timer action")
        });
        timerApi.MapPut("/duration", (DurationInput input, FocusTimer timer) =>
        {
            if (input.DurationSeconds is not > 0)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Duration must be a positive integer in seconds");

            return timer.SetDuration(input.DurationSeconds.Value) is { } snapshot
                ? Results.Ok(snapshot)
                : Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Reset the active session before changing its duration");
        });
    }

    private sealed record DurationInput(
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? DurationSeconds);
}
