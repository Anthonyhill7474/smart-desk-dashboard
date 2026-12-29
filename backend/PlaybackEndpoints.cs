namespace SmartDeskDashboard.Api;

internal static class PlaybackEndpoints
{
    private const string BasePath = "/api/playback";
    internal const string ArtworkPath = BasePath + "/artwork/quiet-orbit.png";

    internal static void MapPlayback(this WebApplication app)
    {
        app.MapGet(BasePath, async (Playback playback, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return ToHttpResult(await playback.GetSnapshotAsync(token));
        });
        app.MapGet(BasePath + "/devices", async (Playback playback, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return ToHttpResult(await playback.GetDevicesAsync(token));
        });
        // A browser form on another origin must not be able to control the linked Spotify account.
        var commands = app.MapGroup(BasePath).AddEndpointFilter(async (invocation, next) =>
        {
            var request = invocation.HttpContext.Request;
            if (request.Headers.TryGetValue("Origin", out var origin)
                && !string.Equals(origin.ToString(), $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Playback requires a same-origin request");

            return await next(invocation);
        });
        commands.MapPost("/{action}", async (string action, Playback playback, CancellationToken token) =>
        {
            PlaybackAction? command = action switch
            {
                "play" => PlaybackAction.Play,
                "pause" => PlaybackAction.Pause,
                "next" => PlaybackAction.Next,
                "previous" => PlaybackAction.Previous,
                _ => null
            };
            return command is { } parsed
                ? ToHttpResult(await playback.ExecuteAsync(new PlaybackCommand(parsed), token))
                : Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown playback action");
        });
        commands.MapPut("/volume", async (VolumeInput input, Playback playback, CancellationToken token) =>
        {
            if (input.Volume is not (>= 0 and <= 100))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Volume must be an integer from 0 to 100");

            return ToHttpResult(await playback.ExecuteAsync(new PlaybackCommand(PlaybackAction.SetVolume, input.Volume.Value), token));
        });
        commands.MapPut("/device", async (DeviceInput input, Playback playback, CancellationToken token) =>
        {
            if (string.IsNullOrWhiteSpace(input.DeviceId) || input.DeviceId.Length > 256)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid playback device ID");

            return ToHttpResult(await playback.ExecuteAsync(new PlaybackCommand(PlaybackAction.SelectDevice, DeviceId: input.DeviceId), token));
        });
        app.MapGet(ArtworkPath, () => Results.File(
            typeof(PlaybackEndpoints).Assembly.GetManifestResourceStream("PlaybackArtwork.quiet-orbit.png")!,
            "image/png"));
    }

    private static IResult ToHttpResult<T>(PlaybackResult<T> result) where T : class
    {
        if (result.Value is { } value)
            return Results.Ok(value);

        var (status, code, title) = result.Failure switch
        {
            PlaybackFailure.Disconnected => (503, "disconnected", "Spotify is disconnected"),
            PlaybackFailure.RateLimited => (429, "rate-limited", "Spotify playback is rate limited"),
            PlaybackFailure.Unsupported => (422, "unsupported", "Playback action is unsupported"),
            PlaybackFailure.DeviceUnavailable => (409, "device-unavailable", "Playback device is unavailable"),
            PlaybackFailure.TimedOut => (504, "timed-out", "Playback request timed out"),
            _ => (503, "unavailable", "Playback unavailable")
        };
        return Results.Problem(statusCode: status, type: "urn:smartdesk:playback:" + code, title: title);
    }

    private sealed record VolumeInput(int? Volume);
    private sealed record DeviceInput(string? DeviceId);
}
