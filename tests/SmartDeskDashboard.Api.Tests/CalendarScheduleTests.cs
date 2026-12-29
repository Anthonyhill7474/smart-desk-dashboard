using SmartDeskDashboard.Api;
using Xunit;

namespace SmartDeskDashboard.Api.Tests;

public class CalendarScheduleTests
{
    [Fact]
    public async Task TodayOverlapsMidnightAndUpcomingUsesStartTimesWithinTheWindow()
    {
        var date = new DateOnly(2026, 12, 29);
        var start = new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.FromHours(11));
        var now = start.AddHours(10);
        CalendarOccurrence[] occurrences =
        [
            Timed("window-end", start.AddDays(7), start.AddDays(7).AddHours(1)),
            Timed("tomorrow", start.AddDays(1), start.AddDays(1).AddHours(1)),
            Timed("ended-at-midnight", start.AddHours(-1), start),
            Timed("overnight", start.AddHours(-2), start.AddHours(1)),
            Timed("in-progress", now.AddMinutes(-1), now.AddMinutes(29)),
            Timed("starts-now", now, now.AddMinutes(30)),
            new AllDayCalendarOccurrence("ended-yesterday", "Sample event", null, date.AddDays(-1), date),
            new AllDayCalendarOccurrence("spans-today", "Sample event", null, date.AddDays(-1), date.AddDays(1)),
            new AllDayCalendarOccurrence("all-day-tomorrow", "Sample event", null, date.AddDays(1), date.AddDays(3)),
            new AllDayCalendarOccurrence("all-day-window-end", "Sample event", null, date.AddDays(7), date.AddDays(8))
        ];
        var provider = new FixtureProvider(occurrences);
        var snapshot = await new CalendarSchedule(provider, new FixedClock(now)).ReadAsync(CancellationToken.None);

        Assert.Equal("available", snapshot.Status);
        Assert.Equal("Australia/Melbourne", snapshot.DisplayTimeZone);
        Assert.Equal(date, snapshot.Date);
        Assert.Equal(date.AddDays(7), snapshot.EndDateExclusive);
        Assert.Equal((date, date.AddDays(7), snapshot.DisplayTimeZone), provider.Query);
        Assert.Equal(["spans-today", "overnight", "in-progress", "starts-now"], snapshot.Today.Select(item => item.Id));
        Assert.Equal(["starts-now", "all-day-tomorrow", "tomorrow"], snapshot.Upcoming.Select(item => item.Id));
        var allDay = Assert.IsType<AllDayCalendarOccurrence>(snapshot.Today[0]);
        Assert.Equal(date.AddDays(-1), allDay.StartDate);
        Assert.Equal(date.AddDays(1), allDay.EndDateExclusive);
    }

    [Theory]
    [InlineData(10, 4, 10, 11, 23)]
    [InlineData(4, 5, 11, 10, 25)]
    public async Task MelbourneTransitionDayUsesLocalMidnightsAndConvertsEachTimedEndpoint(
        int month, int day, int startOffset, int endOffset, int dayHours)
    {
        var start = new DateTimeOffset(2026, month, day, 0, 0, 0, TimeSpan.FromHours(startOffset));
        var nextMidnight = start.AddHours(dayHours);
        var transition = new DateTimeOffset(2026, month, day - 1, 16, 0, 0, TimeSpan.Zero);
        var tokyoOffset = TimeSpan.FromHours(9);
        CalendarOccurrence[] occurrences =
        [
            new TimedCalendarOccurrence("transition", "Sample transition", null,
                transition.AddMinutes(-15).ToOffset(tokyoOffset), transition.AddMinutes(15).ToOffset(tokyoOffset), "Asia/Tokyo"),
            Timed("last-minute", nextMidnight.AddMinutes(-1), nextMidnight),
            Timed("next-day", nextMidnight, nextMidnight.AddHours(1))
        ];
        var snapshot = await new CalendarSchedule(new FixtureProvider(occurrences), new FixedClock(start))
            .ReadAsync(CancellationToken.None);

        Assert.Equal(new DateOnly(2026, month, day), snapshot.Date);
        Assert.Equal(["transition", "last-minute"], snapshot.Today.Select(item => item.Id));
        Assert.Contains(snapshot.Upcoming, item => item.Id == "next-day");
        var timed = Assert.IsType<TimedCalendarOccurrence>(snapshot.Today[0]);
        Assert.Equal("Asia/Tokyo", timed.EventTimeZone);
        Assert.Equal(transition.AddMinutes(-15), timed.Start.ToUniversalTime());
        Assert.Equal(transition.AddMinutes(15), timed.End.ToUniversalTime());
        Assert.Equal(TimeSpan.FromHours(startOffset), timed.Start.Offset);
        Assert.Equal(TimeSpan.FromHours(endOffset), timed.End.Offset);
        Assert.Equal(month == 10 ? new TimeOnly(1, 45) : new TimeOnly(2, 45), TimeOnly.FromDateTime(timed.Start.DateTime));
        Assert.Equal(month == 10 ? new TimeOnly(3, 15) : new TimeOnly(2, 15), TimeOnly.FromDateTime(timed.End.DateTime));
    }

    [Fact]
    public async Task MockExpandsRecurringOccurrencesWithStableIdsAndLocalDates()
    {
        var now = new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.FromHours(10));
        var provider = new MockCalendarProvider(null);
        var sunday = await new CalendarSchedule(provider, new FixedClock(now)).ReadAsync(CancellationToken.None);
        var monday = await new CalendarSchedule(provider, new FixedClock(now.AddHours(23))).ReadAsync(CancellationToken.None);

        var series = sunday.Upcoming.OfType<TimedCalendarOccurrence>().ToArray();
        Assert.Equal(7, series.Length);
        Assert.All(series, occurrence => Assert.Equal("fixture-check-in", occurrence.SeriesId));
        Assert.Equal(7, series.Select(occurrence => occurrence.Id).Distinct().Count());
        Assert.Equal(new DateOnly(2026, 10, 4), DateOnly.FromDateTime(series[0].Start.DateTime));
        Assert.Equal(new TimeOnly(13, 0), TimeOnly.FromDateTime(series[0].Start.DateTime));
        Assert.Equal(series[1], Assert.Single(monday.Today.OfType<TimedCalendarOccurrence>()));
        var workshop = Assert.Single(sunday.Today.OfType<AllDayCalendarOccurrence>());
        Assert.Equal(new DateOnly(2026, 10, 6), workshop.EndDateExclusive);
        Assert.Equal(workshop, Assert.Single(monday.Today.OfType<AllDayCalendarOccurrence>()));
    }

    [Theory]
    [InlineData("empty", "empty")]
    [InlineData("loading", "loading")]
    [InlineData("unavailable", "unavailable")]
    [InlineData("unknown", "unavailable")]
    public async Task NonEventScenariosReturnExplicitStates(string scenario, string expected)
    {
        var now = new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.Zero);
        var snapshot = await new CalendarSchedule(new MockCalendarProvider(scenario), new FixedClock(now))
            .ReadAsync(CancellationToken.None);

        Assert.Equal(expected, snapshot.Status);
        Assert.Empty(snapshot.Today);
        Assert.Empty(snapshot.Upcoming);
    }

    [Fact]
    public async Task MockHonorsRequestCancellation()
    {
        var date = new DateOnly(2026, 10, 4);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await new MockCalendarProvider(null).ReadAsync(date, date.AddDays(7), CalendarSchedule.DisplayZone, new(true)));
    }

    private static TimedCalendarOccurrence Timed(string id, DateTimeOffset start, DateTimeOffset end) =>
        new(id, "Sample event", null, start, end, "Australia/Melbourne");

    internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private sealed class FixtureProvider(CalendarOccurrence[] occurrences) : ICalendarProvider
    {
        public (DateOnly Start, DateOnly End, string Zone) Query { get; private set; }

        public ValueTask<CalendarFeed> ReadAsync(
            DateOnly startDate, DateOnly endDateExclusive, TimeZoneInfo displayZone, CancellationToken cancellationToken)
        {
            Query = (startDate, endDateExclusive, displayZone.Id);
            return ValueTask.FromResult(new CalendarFeed(CalendarAvailability.Available, occurrences));
        }
    }
}
