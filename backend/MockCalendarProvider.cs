using System.Globalization;

namespace SmartDeskDashboard.Api;

internal sealed class MockCalendarProvider(string? scenario) : ICalendarProvider
{
    private static readonly TimeZoneInfo EventZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public ValueTask<CalendarFeed> ReadAsync(
        DateOnly startDate, DateOnly endDateExclusive, TimeZoneInfo displayZone, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var availability = scenario?.ToLowerInvariant() switch
        {
            null or "events" or "empty" => CalendarAvailability.Available,
            "loading" => CalendarAvailability.Loading,
            _ => CalendarAvailability.Unavailable
        };
        if (availability != CalendarAvailability.Available || string.Equals(scenario, "empty", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(new CalendarFeed(availability, []));

        var rangeStart = TimeZoneInfo.ConvertTimeToUtc(startDate.ToDateTime(TimeOnly.MinValue), displayZone);
        var rangeEnd = TimeZoneInfo.ConvertTimeToUtc(endDateExclusive.ToDateTime(TimeOnly.MinValue), displayZone);
        // Include neighboring source dates because the same instant can fall on a different display date.
        var firstEventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(rangeStart, EventZone));
        var lastEventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(rangeEnd, EventZone));
        var occurrences = new List<CalendarOccurrence>();
        for (var date = firstEventDate; date <= lastEventDate; date = date.AddDays(1))
        {
            var local = date.ToDateTime(new TimeOnly(11, 0));
            var start = new DateTimeOffset(local, EventZone.GetUtcOffset(local));
            var end = start.AddMinutes(30);
            if (start < rangeEnd && end > rangeStart)
                occurrences.Add(new TimedCalendarOccurrence("fixture-check-in-" + DateId(date),
                    "Sample daily check-in", "fixture-check-in", start, end, EventZone.Id));
        }

        // Stable date-based fixtures spanning Sunday and Monday.
        for (var date = startDate.AddDays(-1); date < endDateExclusive; date = date.AddDays(1))
        {
            if (date.DayOfWeek == DayOfWeek.Sunday)
                occurrences.Add(new AllDayCalendarOccurrence("fixture-workshop-" + DateId(date),
                    "Sample workshop", "fixture-workshop", date, date.AddDays(2)));
        }

        return ValueTask.FromResult(new CalendarFeed(availability, occurrences));
    }

    private static string DateId(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
