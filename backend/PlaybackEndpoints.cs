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
            return PlaybackResult(await playback.GetSnapshotAsync(token));
        });
        app.MapPost(BasePath + "/{action}", async (string action, Playback playback, CancellationToken token) =>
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
                ? PlaybackResult(await playback.ExecuteAsync(new PlaybackCommand(parsed), token))
                : Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown playback action");
        });
        app.MapPut(BasePath + "/volume", async (VolumeInput input, Playback playback, CancellationToken token) =>
        {
            if (input.Volume is not (>= 0 and <= 100))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Volume must be an integer from 0 to 100");

            return PlaybackResult(await playback.ExecuteAsync(new PlaybackCommand(PlaybackAction.SetVolume, input.Volume.Value), token));
        });
        app.MapGet(ArtworkPath, () => Results.File(
            typeof(PlaybackEndpoints).Assembly.GetManifestResourceStream("PlaybackArtwork.quiet-orbit.png")!,
            "image/png"));
    }

    private static IResult PlaybackResult(PlaybackSnapshot? snapshot) => snapshot is null
        ? Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Playback unavailable")
        : Results.Ok(snapshot);

    private sealed record VolumeInput(int? Volume);
}
