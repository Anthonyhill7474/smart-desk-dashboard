namespace SmartDeskDashboard.Api;

internal static class PlaybackEndpoints
{
    private const string BasePath = "/api/playback";
    internal const string ArtworkPath = BasePath + "/artwork/quiet-orbit.png";

    internal static void MapPlayback(this WebApplication app)
    {
        app.MapGet(BasePath, (MockPlayback playback, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return playback.GetSnapshot();
        });
        app.MapPost(BasePath + "/{action}", (string action, MockPlayback playback) => action switch
        {
            "play" => Results.Ok(playback.Play()),
            "pause" => Results.Ok(playback.Pause()),
            "next" => Results.Ok(playback.Next()),
            "previous" => Results.Ok(playback.Previous()),
            _ => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown playback action")
        });
        app.MapPut(BasePath + "/volume", (VolumeInput input, MockPlayback playback) =>
            playback.SetVolume(input.Volume) is { } snapshot
                ? Results.Ok(snapshot)
                : Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Volume must be an integer from 0 to 100"));
        app.MapGet(ArtworkPath, () => Results.File(
            typeof(PlaybackEndpoints).Assembly.GetManifestResourceStream("PlaybackArtwork.quiet-orbit.png")!,
            "image/png"));
    }

    private sealed record VolumeInput(int? Volume);
}
