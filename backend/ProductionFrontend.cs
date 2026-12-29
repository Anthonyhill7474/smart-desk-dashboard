using Microsoft.Extensions.FileProviders;

namespace SmartDeskDashboard.Api;

internal static class ProductionFrontend
{
    internal static void UseProductionFrontend(this WebApplication app)
    {
        var files = app.Environment.WebRootFileProvider;
        if (!files.GetFileInfo("index.html").Exists &&
            app.Configuration[WebHostDefaults.WebRootKey] is null &&
            File.Exists(Path.Combine(app.Environment.ContentRootPath, "SmartDeskDashboard.Api.csproj")))
        {
            // Source checkout: dotnet run uses the backend project directory as its content root.
            var dist = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "frontend", "dist"));
            if (File.Exists(Path.Combine(dist, "index.html")))
            {
                var distFiles = new PhysicalFileProvider(dist);
                app.Lifetime.ApplicationStopped.Register(distFiles.Dispose);
                files = distFiles;
            }
        }

        var index = files.GetFileInfo("index.html");
        if (index.PhysicalPath is not string indexPath || !index.Exists)
            return;

        app.UseWhen(context => context.GetEndpoint() is null &&
            (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
            !context.Request.Path.StartsWithSegments("/api"), frontend =>
        {
            frontend.UseStaticFiles(new StaticFileOptions { FileProvider = files });
            frontend.Use(async (context, next) =>
            {
                var path = context.Request.Path;
                if (path.StartsWithSegments("/assets") || Path.HasExtension(path.Value?.TrimEnd('/')))
                {
                    await next(context);
                    return;
                }

                context.Response.Headers.CacheControl = "no-cache";
                await Results.File(indexPath, "text/html").ExecuteAsync(context);
            });
        });
    }
}
