using System.Net;

namespace SmartDeskDashboard.Api;

internal static class SpotifyAuthorizationEndpoints
{
    private const string BrowserCookie = "SmartDeskSpotifyAttempt";

    public static bool IsSelected(IConfiguration configuration) =>
        string.Equals(configuration["Integrations:Spotify:Provider"], "Spotify", StringComparison.OrdinalIgnoreCase);

    public static void AddSpotifyAuthorization(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHttpClient<SpotifyTokenClient>(http =>
        {
            http.Timeout = TimeSpan.FromSeconds(10);
            http.MaxResponseContentBufferSize = 32 * 1024;
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false
        })
        .RemoveAllLoggers();
        builder.Services.AddSingleton<SpotifyAuthorization>();
        builder.Services.AddSingleton<ISpotifyStatusSource>(services => services.GetRequiredService<SpotifyAuthorization>());
    }

    public static void MapSpotifyAuthorization(this WebApplication app)
    {
        var routes = app.MapGroup(SpotifyAuthorization.Path);
        routes.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self' https://accounts.spotify.com";

            if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                context.Request.Scheme != "http" || context.Request.Host.Value != "127.0.0.1:5080" ||
                !context.RequestServices.GetRequiredService<SpotifyAuthorization>().IsConfigured)
                return Results.NotFound();

            if (HttpMethods.IsPost(context.Request.Method) && context.Request.Headers.Origin != SpotifyAuthorization.Origin)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            return await next(invocation);
        });
        routes.MapGet("", (SpotifyAuthorization spotify) => Results.Content($$"""
            <!doctype html>
            <html lang="en">
            <meta charset="utf-8">
            <title>Spotify authorization</title>
            <h1>Spotify authorization</h1>
            <p>Connection status: {{spotify.GetState()}}</p>
            <form method="post" action="{{SpotifyAuthorization.Path}}/connect">
              <button>Authorize Spotify</button>
            </form>
            <form method="post" action="{{SpotifyAuthorization.Path}}/disconnect">
              <button>Disconnect Spotify</button>
            </form>
            </html>
            """, "text/html; charset=utf-8"));
        routes.MapPost("/connect", ConnectAsync);
        routes.MapGet("/callback", CallbackAsync);
        routes.MapPost("/disconnect", DisconnectAsync);
    }

    private static async Task<IResult> ConnectAsync(HttpContext context, SpotifyAuthorization spotify,
        CancellationToken cancellationToken)
    {
        var (location, browserNonce) = await spotify.BeginAsync(cancellationToken);
        var options = BrowserCookieOptions();
        options.MaxAge = SpotifyAuthorization.AttemptLifetime;
        context.Response.Cookies.Append(BrowserCookie, browserNonce, options);
        return SeeOther(context, location);
    }

    private static async Task<IResult> CallbackAsync(HttpContext context, SpotifyAuthorization spotify,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var state = query["state"];
        var code = query["code"];
        var error = query["error"];
        var hasCode = code.Count == 1 && !string.IsNullOrWhiteSpace(code[0]);
        var validReply = hasCode && error.Count == 0 ||
            code.Count == 0 && error.Count == 1 && !string.IsNullOrWhiteSpace(error[0]);
        if (state.Count != 1 || string.IsNullOrWhiteSpace(state[0]) || !validReply ||
            !await spotify.CompleteAsync(state[0]!, context.Request.Cookies[BrowserCookie], hasCode ? code[0] : null, cancellationToken))
            return Results.BadRequest();

        context.Response.Cookies.Delete(BrowserCookie, BrowserCookieOptions());
        return SeeOther(context, SpotifyAuthorization.Path);
    }

    private static async Task<IResult> DisconnectAsync(HttpContext context, SpotifyAuthorization spotify,
        CancellationToken cancellationToken)
    {
        await spotify.DisconnectAsync(cancellationToken);
        context.Response.Cookies.Delete(BrowserCookie, BrowserCookieOptions());
        return SeeOther(context, SpotifyAuthorization.Path);
    }

    private static CookieOptions BrowserCookieOptions() => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = SpotifyAuthorization.Path
    };

    private static IResult SeeOther(HttpContext context, string location)
    {
        // Set the protocol redirect directly so redirect logging never records its query.
        context.Response.Headers.Location = location;
        return Results.StatusCode(StatusCodes.Status303SeeOther);
    }
}
