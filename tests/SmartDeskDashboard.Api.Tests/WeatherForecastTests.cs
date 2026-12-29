using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class WeatherForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 3, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public void MissingLocationUsesMelbourneAndAllFieldsCanBeOverridden()
    {
        Assert.Equal(new WeatherLocation("Melbourne", -37.8136m, 144.9631m, "Australia/Melbourne"), DefaultLocation());
        Assert.Equal(new WeatherLocation("Fixture Harbour", 90m, -180m, "Pacific/Auckland"),
            ReadLocation(new Dictionary<string, string?>
            {
                ["Name"] = "  Fixture Harbour  ", ["Latitude"] = "90", ["Longitude"] = "-180",
                ["TimeZone"] = "Pacific/Auckland"
            }));
    }

    [Theory]
    [InlineData("Name", null)]
    [InlineData("Name", "   ")]
    [InlineData("Name", "Fixture\nHarbour")]
    [InlineData("Latitude", "-90.01")]
    [InlineData("Latitude", "90.01")]
    [InlineData("Latitude", "NaN")]
    [InlineData("Latitude", "45,2")]
    [InlineData("Longitude", "-180.01")]
    [InlineData("Longitude", "180.01")]
    [InlineData("Longitude", "1e2")]
    [InlineData("TimeZone", "Fixture/Unavailable")]
    public void RejectsInvalidOrPartialLocation(string key, string? value)
    {
        var fields = new Dictionary<string, string?>
        {
            ["Name"] = "Fixture Harbour", ["Latitude"] = "45.2", ["Longitude"] = "-150.4", ["TimeZone"] = "Pacific/Auckland"
        };
        fields[key] = value;
        Assert.Null(ReadLocation(fields));
    }

    [Fact]
    public async Task MockForecastUsesLocationTimeAndSyntheticValuesAcrossDaylightSaving()
    {
        var mock = new MockWeatherProvider(null);
        var beforeTransition = Now.AddHours(-1);
        var forecast = Assert.IsType<WeatherForecast>(await mock.ReadAsync(DefaultLocation(), beforeTransition, default));
        Assert.Equal("Synthetic weather fixture", forecast.Attribution);
        Assert.Equal(new CurrentWeather(beforeTransition.ToOffset(TimeSpan.FromHours(10)), 21, "Partly cloudy"), forecast.Current);
        Assert.Equal(TimeSpan.FromHours(10), forecast.Current.ObservedAt.Offset);

        Assert.Equal(24, forecast.Hourly.Count);
        Assert.Equal(new HourlyWeather(beforeTransition.AddMinutes(30).ToOffset(TimeSpan.FromHours(10)), 19, "Showers", 65),
            forecast.Hourly[0]);
        Assert.Equal(TimeSpan.FromHours(10), forecast.Hourly[0].Time.Offset);
        Assert.Equal(TimeSpan.FromHours(11), forecast.Hourly[1].Time.Offset);
        Assert.Equal(3, forecast.Hourly[1].Time.Hour);
        Assert.Equal(15, forecast.Hourly[1].PrecipitationProbabilityPercent);
        Assert.All(forecast.Hourly.Zip(forecast.Hourly.Skip(1)), pair =>
            Assert.Equal(TimeSpan.FromHours(1), pair.Second.Time - pair.First.Time));

        Assert.Equal(7, forecast.Daily.Count);
        Assert.Equal(new DailyWeather(new DateOnly(2026, 10, 4), 24, 13, "Partly cloudy", 20), forecast.Daily[0]);
        Assert.Equal(new DailyWeather(new DateOnly(2026, 10, 5), 25, 14, "Showers", 70), forecast.Daily[1]);
        Assert.Equal(new DateOnly(2026, 10, 10), forecast.Daily[^1].Date);
        Assert.All(forecast.Daily, day => Assert.True(day.HighCelsius >= day.LowCelsius));
    }

    [Fact]
    public async Task HourlyForecastStartsOnTheNextLocationHourForFractionalOffsets()
    {
        var location = new WeatherLocation("Fixture Plains", -34.9m, 138.6m, "Australia/Adelaide");
        var forecast = Assert.IsType<WeatherForecast>(
            await new MockWeatherProvider("forecast").ReadAsync(location, Now.AddDays(-1).AddMinutes(-10), default));
        Assert.Equal(new DateTimeOffset(2026, 10, 3, 1, 0, 0, TimeSpan.FromHours(9.5)), forecast.Hourly[0].Time);
        Assert.Equal(TimeSpan.FromHours(9.5), forecast.Hourly[0].Time.Offset);
    }

    [Fact]
    public async Task RefreshIsBoundedAndPreservesLastGoodUntilRecovery()
    {
        var clock = new FixtureClock();
        var provider = new FixtureProvider();
        var cache = CreateCache(provider, clock);
        var unavailable = await cache.ReadAsync(default);
        Assert.Equal(new WeatherSnapshot("unavailable", DefaultLocation(), null, Now, null), unavailable);
        Assert.Same(unavailable, await cache.ReadAsync(default));
        Assert.Equal(1, provider.Calls);

        clock.Advance(WeatherForecastCache.RefreshInterval);
        provider.Read = new MockWeatherProvider("forecast").ReadAsync;
        var available = await cache.ReadAsync(default);
        Assert.Equal("available", available.Status);
        Assert.Equal(clock.GetUtcNow(), available.LastAttemptAt);
        Assert.Equal(available.LastAttemptAt, available.LastUpdatedAt);
        Assert.NotNull(available.Forecast);

        provider.Read = (_, _, _) => throw new InvalidOperationException("Synthetic provider failure");
        clock.Advance(WeatherForecastCache.RefreshInterval - TimeSpan.FromSeconds(1));
        Assert.Same(available, await cache.ReadAsync(default));
        Assert.Equal(2, provider.Calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        var stale = await cache.ReadAsync(default);
        Assert.Equal("stale", stale.Status);
        Assert.Equal(clock.GetUtcNow(), stale.LastAttemptAt);
        Assert.Equal(available.LastUpdatedAt, stale.LastUpdatedAt);
        Assert.Same(available.Forecast, stale.Forecast);
        Assert.Same(stale, await cache.ReadAsync(default));
        Assert.Equal(3, provider.Calls);

        clock.Advance(WeatherForecastCache.RefreshInterval);
        provider.Read = new MockWeatherProvider("forecast").ReadAsync;
        var recovered = await cache.ReadAsync(default);
        Assert.Equal("available", recovered.Status);
        Assert.Equal(clock.GetUtcNow(), recovered.LastUpdatedAt);
        Assert.NotSame(available.Forecast, recovered.Forecast);
        Assert.Equal(4, provider.Calls);
    }

    [Fact]
    public async Task ConcurrentReadersShareRefreshAndCancelIndependently()
    {
        var completion = new TaskCompletionSource<WeatherForecast?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FixtureProvider { Read = (_, _, _) => completion.Task };
        var cache = CreateCache(provider, new FixtureClock());
        using var caller = new CancellationTokenSource();
        var cancelled = cache.ReadAsync(caller.Token);
        var waiting = cache.ReadAsync(default);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(waiting.IsCompleted);
        Assert.Equal(1, provider.Calls);

        completion.SetResult(await new MockWeatherProvider(null).ReadAsync(DefaultLocation(), Now, default));
        Assert.Equal("available", (await waiting.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task ProviderTimeoutReturnsUnavailableEvenIfProviderIsStillPending()
    {
        var completion = new TaskCompletionSource<WeatherForecast?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken providerToken = default;
        var provider = new FixtureProvider
        {
            Read = (_, _, token) =>
            {
                providerToken = token;
                return completion.Task;
            }
        };
        var cache = CreateCache(provider, new FixtureClock());
        try
        {
            var snapshot = await cache.ReadAsync(default).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(providerToken.IsCancellationRequested);
            Assert.Equal("unavailable", snapshot.Status);
            Assert.Null(snapshot.LastUpdatedAt);
            Assert.False(completion.Task.IsCompleted);
            Assert.Same(snapshot, await cache.ReadAsync(default));
            Assert.Equal(1, provider.Calls);
        }
        finally
        {
            completion.TrySetResult(null);
        }
    }

    private static WeatherLocation DefaultLocation() => Assert.IsType<WeatherLocation>(ReadLocation([]));

    private static WeatherLocation? ReadLocation(Dictionary<string, string?> fields) =>
        WeatherLocation.Read(new ConfigurationBuilder().AddInMemoryCollection(
            fields.Select(field => KeyValuePair.Create($"Weather:Location:{field.Key}", field.Value)))
            .Build().GetSection("Weather:Location"));

    private static WeatherForecastCache CreateCache(IWeatherProvider provider, TimeProvider clock) =>
        new(DefaultLocation(), provider, clock, NullLogger<WeatherForecastCache>.Instance);

    internal sealed class FixtureClock : TimeProvider
    {
        private TimeSpan elapsed;
        public override DateTimeOffset GetUtcNow() => Now + elapsed;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => elapsed.Ticks;
        public void Advance(TimeSpan duration) => elapsed += duration;
    }

    private sealed class FixtureProvider : IWeatherProvider
    {
        public int Calls { get; private set; }
        public Func<WeatherLocation, DateTimeOffset, CancellationToken, Task<WeatherForecast?>> Read { get; set; } =
            (_, _, _) => Task.FromResult<WeatherForecast?>(null);

        public Task<WeatherForecast?> ReadAsync(
            WeatherLocation location, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Calls++;
            return Read(location, now, cancellationToken);
        }
    }
}
