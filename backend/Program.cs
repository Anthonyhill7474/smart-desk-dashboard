using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmartDeskDashboard.Api;
using SmartDeskDashboard.Api.Hardware;

await Program.BuildApplication(args).RunAsync();

internal partial class Program
{
    internal static WebApplication BuildApplication(string[] args, IHardwareProvider? hardwareProvider = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(Program).Assembly.GetName().Name
        });
        // Hosting request logs include query strings, even for callbacks received after authorization is disabled.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        builder.Services.AddSingleton<DashboardNavigation>();
        builder.Services.AddSingleton<GlobalNavigationControls>();
        builder.Services.AddSingleton<PageControls>();
        builder.Services.AddSingleton<DashboardState>();
        builder.Services.AddSingleton<DashboardUpdates>();
        builder.Services.AddHostedService(services => services.GetRequiredService<DashboardUpdates>());
        builder.Services.AddSingleton<SpotifyIntegrationStatus>();
        builder.Services.AddSingleton<ICalendarProvider>(new MockCalendarProvider(
            builder.Configuration["Calendar:MockScenario"]));
        builder.Services.AddSingleton<CalendarSchedule>();
        var weatherLocation = WeatherLocation.Read(builder.Configuration.GetSection("Weather:Location"));
        builder.Services.AddSingleton<IWeatherProvider>(new MockWeatherProvider(
            builder.Configuration["Weather:MockScenario"]));
        builder.Services.AddSingleton(services => new WeatherForecastCache(
            weatherLocation, services.GetRequiredService<IWeatherProvider>(),
            services.GetRequiredService<TimeProvider>(), services.GetRequiredService<ILogger<WeatherForecastCache>>()));
        builder.Services.AddSingleton(_ => MockFitnessData.Create());
        builder.Services.AddSingleton(MockInvestmentData.Create(builder.Configuration["Investments:Watchlist"]));
        var useSpotifyAuthorization = SpotifyAuthorizationEndpoints.IsSelected(builder.Configuration);
        if (useSpotifyAuthorization)
            builder.AddSpotifyAuthorization();
        builder.Services.TryAddSingleton(TimeProvider.System);
        var playbackProvider = builder.Configuration["Playback:Provider"] ?? "Mock";
        if (useSpotifyAuthorization && string.Equals(playbackProvider, "Spotify", StringComparison.OrdinalIgnoreCase))
        {
            builder.Services.AddHttpClient("SpotifyPlayback", http => http.MaxResponseContentBufferSize = 256 * 1024)
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    UseProxy = false
                })
                .RemoveAllLoggers();
            builder.Services.AddSingleton(services => new SpotifyPlayback(
                services.GetRequiredService<SpotifyAuthorization>(),
                services.GetRequiredService<IHttpClientFactory>().CreateClient("SpotifyPlayback"),
                services.GetRequiredService<TimeProvider>()));
            builder.Services.AddSingleton<IPlaybackProvider>(services => services.GetRequiredService<SpotifyPlayback>());
            builder.Services.AddHostedService<SpotifyPlaybackRefresh>();
        }
        else
        {
            builder.Services.AddSingleton<IPlaybackProvider>(_ =>
                string.Equals(playbackProvider, "Mock", StringComparison.OrdinalIgnoreCase)
                    ? MockPlayback.CreateDefault(TimeProvider.System)
                    : new UnavailablePlaybackProvider(
                        string.Equals(playbackProvider, "Spotify", StringComparison.OrdinalIgnoreCase)
                            ? PlaybackFailure.Disconnected : PlaybackFailure.Unavailable));
        }
        builder.Services.AddSingleton<Playback>();
        builder.Services.AddSingleton(_ => new FocusTimer(TimeProvider.System));
        var defaultDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartDeskDashboard");
        var taskDataDirectory = builder.Configuration["Tasks:DataDirectory"] ?? defaultDataDirectory;
        builder.Services.AddSingleton(services => new LocalTaskStore(
            Path.GetFullPath(taskDataDirectory, builder.Environment.ContentRootPath),
            services.GetRequiredService<TimeProvider>()));
        var preferencesDataDirectory = builder.Configuration["Preferences:DataDirectory"] ?? defaultDataDirectory;
        builder.Services.AddSingleton(new DashboardPreferenceStore(
            Path.GetFullPath(preferencesDataDirectory, builder.Environment.ContentRootPath)));
        builder.Services.AddSignalR();
        var isDevelopment = builder.Environment.IsDevelopment();
        var historyCapacity = isDevelopment ? builder.Configuration.GetValue("Hardware:EventHistoryCapacity", 100) : 0;
        ArgumentOutOfRangeException.ThrowIfNegative(historyCapacity);
        builder.Services.AddSingleton(services =>
            new HardwareEventDispatcher(historyCapacity, services.GetRequiredService<GlobalNavigationControls>(),
                services.GetRequiredService<PageControls>()));
        var useSimulator = isDevelopment &&
            string.Equals(builder.Configuration["Hardware:Provider"], "Simulated", StringComparison.OrdinalIgnoreCase);
        IHardwareProvider provider = hardwareProvider ?? (useSimulator
            ? new SimulatedHardwareProvider()
            : new UnavailableHardwareProvider());
        // The consumer owns provider disposal. Register the instance so DI does not dispose it again.
        builder.Services.AddSingleton(provider);
        builder.Services.AddSingleton<HardwareEventConsumer>();
        builder.Services.AddHostedService(services => services.GetRequiredService<HardwareEventConsumer>());
        builder.Services.AddSingleton(services =>
        {
            var hardware = services.GetRequiredService<HardwareEventConsumer>();
            if (!useSimulator)
                return new LedOutput(hardware.TrySetLedAsync);

            return new LedOutput(hardware.TrySetLedAsync, services.GetRequiredService<DashboardUpdates>().QueueLedSnapshot);
        });
        builder.Services.AddHostedService<FocusTimerLighting>();

        configureServices?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
                ? badRequest.StatusCode
                : StatusCodes.Status500InternalServerError,
            ExceptionHandler = context => Results.Problem(statusCode: context.Response.StatusCode)
                .ExecuteAsync(context)
        });
        app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"), api =>
            api.UseStatusCodePages(context =>
                Results.Problem(statusCode: context.HttpContext.Response.StatusCode)
                    .ExecuteAsync(context.HttpContext)));

        app.MapGet("/api/health", () => Results.Ok(new { status = "healthy" }));
        app.MapGet("/api/settings", (HardwareEventConsumer hardware, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return new DeviceSettingsSnapshot(useSimulator ? "simulated" : "unavailable", hardware.IsAvailable);
        });
        app.MapGet("/api/settings/integrations", (SpotifyIntegrationStatus spotify, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return spotify.GetSnapshot(context);
        });
        app.MapGet("/api/navigation", (DashboardNavigation navigation, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return navigation.GetSnapshot();
        });
        app.MapPut("/api/navigation", (PageSelection selection, DashboardState state, DashboardUpdates updates) =>
        {
            var (navigation, update) = state.SelectPage(selection.PageId);
            if (navigation is null)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown page ID");

            if (update is not null)
                updates.QueueState();

            return Results.Ok(navigation);
        });
        app.MapGet("/api/dashboard/state", (DashboardState state, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return state.GetSnapshot();
        });
        app.MapHub<DashboardHub>("/api/dashboard/updates");
        if (useSpotifyAuthorization)
            app.MapSpotifyAuthorization();
        app.MapPlayback();
        app.MapFocusTimer();
        app.MapLocalTasks();
        app.MapDashboardPreferences();
        app.MapGet("/api/calendar", (CalendarSchedule calendar, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return calendar.ReadAsync(token);
        });
        app.MapGet("/api/weather", (WeatherForecastCache weather, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return weather.ReadAsync(token);
        });
        app.MapGet("/api/fitness", (FitnessSnapshot fitness, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return fitness;
        });
        app.MapGet("/api/investments", (InvestmentWatchlist watchlist, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return watchlist;
        });
        if (isDevelopment)
        {
            app.MapGet("/api/diagnostics/control-mappings", (PageControls controls, HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return controls.GetEffectiveMappings();
            });
            app.MapHub<HardwareDiagnosticsHub>("/api/diagnostics/hardware-events");
        }
        if (useSimulator)
        {
            app.MapHub<SimulatorLedHub>("/api/simulator/leds/updates");
            app.MapGet("/api/simulator/buttons", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Results.NoContent();
            });
            app.MapPost("/api/simulator/buttons", InjectButton);
            app.MapPost("/api/simulator/encoder", InjectEncoder);
            app.MapPut("/api/simulator/availability", SetSimulatorAvailability);
            app.MapGet("/api/simulator/leds", (LedOutput output, HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return output.GetSnapshot();
            });
            app.MapPut("/api/simulator/leds/{led}", SetSimulatorLed);
            app.MapPut("/api/simulator/leds/all-off", async (LedOutput output, CancellationToken token) =>
                SimulatorLedResult(await output.OverrideAllOffAsync(token)));
            app.MapDelete("/api/simulator/leds/overrides", async (LedOutput output, CancellationToken token) =>
                SimulatorLedResult(await output.ClearOverridesAsync(token)));
        }

        if (app.Environment.IsProduction())
            app.UseProductionFrontend();

        return app;
    }

    private sealed record PageSelection(string? PageId);
    private sealed record DeviceSettingsSnapshot(string HardwareProvider, bool IsHardwareAvailable);

    private static IResult InjectButton(ButtonInput input, IHardwareProvider hardware)
    {
        if (input.Button is not (>= (int)ButtonId.Button1 and <= (int)ButtonId.Button5))
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown button ID");

        InputEdge? edge = input.Edge switch
        {
            nameof(InputEdge.Pressed) => InputEdge.Pressed,
            nameof(InputEdge.Released) => InputEdge.Released,
            _ => null
        };
        if (edge is null)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown button edge");

        var simulator = (SimulatedHardwareProvider)hardware;
        return SimulatorInputResult(simulator.TryPublishInput(new ButtonEvent((ButtonId)input.Button.Value, edge.Value)));
    }

    private static IResult InjectEncoder(EncoderInput input, IHardwareProvider hardware)
    {
        var simulator = (SimulatedHardwareProvider)hardware;
        return input.Action switch
        {
            nameof(EncoderDirection.Clockwise) => SimulatorInputResult(
                simulator.TryPublishInput(new EncoderRotationEvent(EncoderDirection.Clockwise))),
            nameof(EncoderDirection.CounterClockwise) => SimulatorInputResult(
                simulator.TryPublishInput(new EncoderRotationEvent(EncoderDirection.CounterClockwise))),
            "Click" => SimulatorInputResult(simulator.TryPublishEncoderClick()),
            _ => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown encoder action")
        };
    }

    private static IResult SimulatorInputResult(bool accepted) =>
        accepted
            ? Results.NoContent()
            : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Simulator could not accept input");

    private static IResult SetSimulatorAvailability(AvailabilityInput input, IHardwareProvider hardware)
    {
        if (input.IsAvailable is not bool available)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Hardware availability is required");

        var simulator = (SimulatedHardwareProvider)hardware;
        return simulator.TrySetAvailability(available)
            ? Results.NoContent()
            : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Simulator could not change availability");
    }

    private static async Task<IResult> SetSimulatorLed(
        int led, LedColorInput input, LedOutput output, CancellationToken cancellationToken)
    {
        if (input.Red is not byte red || input.Green is not byte green || input.Blue is not byte blue)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "All three RGB channels are required");

        return SimulatorLedResult(await output.SetOverrideAsync(
            new LedCommand((LedId)led, new RgbColor(red, green, blue)), cancellationToken));
    }

    private static IResult SimulatorLedResult(LedWriteResult result) =>
        result switch
        {
            LedWriteResult.Applied => Results.NoContent(),
            LedWriteResult.InvalidLed => Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown LED ID"),
            _ => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "LED output could not be applied")
        };

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record LedColorInput(
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] byte? Red,
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] byte? Green,
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] byte? Blue);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record EncoderInput(string? Action);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record AvailabilityInput(bool? IsAvailable);

    private sealed record ButtonInput(
        [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? Button,
        string? Edge);
}
