using System.Globalization;

namespace SmartDeskDashboard.Api;

internal sealed record WeatherLocation(string Name, decimal Latitude, decimal Longitude, string TimeZone)
{
    public static WeatherLocation? Read(IConfigurationSection section)
    {
        if (!section.Exists())
            return new("Melbourne", -37.8136m, 144.9631m, "Australia/Melbourne");

        var name = section["Name"]?.Trim();
        var timeZone = section["TimeZone"];
        if (name is null || name.Length is < 1 or > 100 || name.Any(char.IsControl) ||
            !TryCoordinate(section["Latitude"], 90, out var latitude) ||
            !TryCoordinate(section["Longitude"], 180, out var longitude) ||
            string.IsNullOrWhiteSpace(timeZone) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone) || !zone.HasIanaId)
            return null;

        return new(name, latitude, longitude, zone.Id);
    }

    private static bool TryCoordinate(string? value, decimal limit, out decimal coordinate) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out coordinate) && coordinate >= -limit && coordinate <= limit;
}

internal sealed record CurrentWeather(DateTimeOffset ObservedAt, int TemperatureCelsius, string Conditions);
internal sealed record HourlyWeather(
    DateTimeOffset Time, int TemperatureCelsius, string Conditions, int PrecipitationProbabilityPercent);
internal sealed record DailyWeather(
    DateOnly Date, int HighCelsius, int LowCelsius, string Conditions, int PrecipitationProbabilityPercent);
internal sealed record WeatherForecast(
    string Attribution, CurrentWeather Current, IReadOnlyList<HourlyWeather> Hourly, IReadOnlyList<DailyWeather> Daily);

internal interface IWeatherProvider
{
    // Return null when a forecast is unavailable. Providers must honor cancellation.
    Task<WeatherForecast?> ReadAsync(WeatherLocation location, DateTimeOffset now, CancellationToken cancellationToken);
}

internal sealed record WeatherSnapshot(
    string Status, WeatherLocation? Location, WeatherForecast? Forecast,
    DateTimeOffset? LastAttemptAt, DateTimeOffset? LastUpdatedAt);

internal sealed class WeatherForecastCache(
    WeatherLocation? location, IWeatherProvider provider, TimeProvider clock, ILogger<WeatherForecastCache> logger)
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);

    private readonly object sync = new();
    private Task<WeatherSnapshot>? refresh;
    private WeatherForecast? lastGood;
    private DateTimeOffset? lastUpdatedAt;
    private long lastCompleted;

    public Task<WeatherSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (location is null)
            return Task.FromResult(new WeatherSnapshot("unavailable", null, null, null, null));

        lock (sync)
        {
            if (refresh is null || (refresh.IsCompleted && clock.GetElapsedTime(lastCompleted) >= RefreshInterval))
                refresh = RefreshAsync(location);

            // A departing client stops waiting without interrupting the shared refresh.
            return refresh.WaitAsync(cancellationToken);
        }
    }

    private async Task<WeatherSnapshot> RefreshAsync(WeatherLocation validLocation)
    {
        var lastAttemptAt = clock.GetUtcNow();
        WeatherForecast? forecast = null;
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        try
        {
            forecast = await provider.ReadAsync(validLocation, lastAttemptAt, timeout.Token).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            logger.LogWarning("Weather forecast refresh timed out.");
        }
        catch (Exception)
        {
            logger.LogWarning("Weather forecast refresh failed.");
        }

        lock (sync)
        {
            lastCompleted = clock.GetTimestamp();
            if (forecast is not null)
            {
                lastGood = forecast;
                lastUpdatedAt = clock.GetUtcNow();
            }

            var status = forecast is not null ? "available" : lastGood is not null ? "stale" : "unavailable";
            return new(status, validLocation, lastGood, lastAttemptAt, lastUpdatedAt);
        }
    }
}
