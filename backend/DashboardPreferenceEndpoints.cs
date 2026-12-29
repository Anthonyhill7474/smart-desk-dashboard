namespace SmartDeskDashboard.Api;

internal static class DashboardPreferenceEndpoints
{
    internal static void MapDashboardPreferences(this WebApplication app)
    {
        var api = app.MapGroup("/api/settings/preferences");
        api.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try
            {
                return await next(context);
            }
            catch (PreferenceStorageCorruptedException)
            {
                return Results.Problem(
                    type: "urn:smart-desk-dashboard:problem:preference-storage-corrupted",
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Preference storage is corrupted",
                    detail: "Stop the backend and back up preferences.json. Restore a valid file or move the damaged file aside to use defaults, then restart the backend.");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Preference storage is unavailable",
                    detail: "Check that the configured preferences directory is accessible to the backend and retry.");
            }
        });
        api.MapGet("", (DashboardPreferenceStore store) => store.Get());
        api.MapPut("", (DashboardPreferences preferences, DashboardPreferenceStore store) =>
            store.Save(preferences, out var saved) is { } error
                ? Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid preferences", detail: error)
                : Results.Ok(saved));
        api.MapPut("/appearance", (AppearancePreferences appearance, DashboardPreferenceStore store) =>
            store.SaveAppearance(appearance, out var saved) is { } error
                ? Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid appearance", detail: error)
                : Results.Ok(saved));
    }
}
