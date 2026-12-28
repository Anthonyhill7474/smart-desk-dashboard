await Program.BuildApplication(args).RunAsync();

internal partial class Program
{
    internal static WebApplication BuildApplication(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(Program).Assembly.GetName().Name
        });
        var app = builder.Build();
        app.MapGet("/api/health", () => Results.Ok(new { status = "healthy" }));
        return app;
    }
}
