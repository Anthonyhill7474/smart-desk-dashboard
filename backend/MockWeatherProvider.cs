namespace SmartDeskDashboard.Api;

internal sealed class MockWeatherProvider(string? scenario) : IWeatherProvider
{
    public Task<WeatherForecast?> ReadAsync(
        WeatherLocation location, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scenario is not (null or "forecast"))
            return Task.FromResult<WeatherForecast?>(null);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(location.TimeZone);
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var nextHour = now.AddTicks(TimeSpan.TicksPerHour - localNow.Ticks % TimeSpan.TicksPerHour);
        var hourly = Enumerable.Range(0, 24).Select(hour => new HourlyWeather(
            TimeZoneInfo.ConvertTime(nextHour.AddHours(hour), zone),
            19 + hour % 6, hour % 4 == 0 ? "Showers" : "Partly cloudy", hour % 4 == 0 ? 65 : 15)).ToArray();
        var daily = Enumerable.Range(0, 7).Select(day => new DailyWeather(
            today.AddDays(day), 24 + day % 3, 13 + day % 4,
            day % 3 == 1 ? "Showers" : "Partly cloudy", day % 3 == 1 ? 70 : 20)).ToArray();

        return Task.FromResult<WeatherForecast?>(new("Synthetic weather fixture",
            new CurrentWeather(localNow, 21, "Partly cloudy"), hourly, daily));
    }
}
