using System.Text.Json.Serialization;

namespace SmartDeskDashboard.Api;

[JsonDerivedType(typeof(TimedCalendarOccurrence), "timed")]
[JsonDerivedType(typeof(AllDayCalendarOccurrence), "allDay")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
internal abstract record CalendarOccurrence(string Id, string Title, string? SeriesId);

internal sealed record TimedCalendarOccurrence(
    string Id, string Title, string? SeriesId, DateTimeOffset Start, DateTimeOffset End, string EventTimeZone)
    : CalendarOccurrence(Id, Title, SeriesId);

internal sealed record AllDayCalendarOccurrence(
    string Id, string Title, string? SeriesId, DateOnly StartDate, DateOnly EndDateExclusive)
    : CalendarOccurrence(Id, Title, SeriesId);

internal enum CalendarAvailability { Available, Loading, Unavailable }

internal sealed record CalendarFeed(CalendarAvailability Availability, IReadOnlyList<CalendarOccurrence> Occurrences);

internal interface ICalendarProvider
{
    // Return expanded occurrences overlapping the requested local dates. The end date is exclusive.
    ValueTask<CalendarFeed> ReadAsync(
        DateOnly startDate, DateOnly endDateExclusive, TimeZoneInfo displayZone, CancellationToken cancellationToken);
}

internal sealed record CalendarSnapshot(
    string Status, string DisplayTimeZone, DateOnly Date, DateOnly EndDateExclusive,
    IReadOnlyList<CalendarOccurrence> Today, IReadOnlyList<CalendarOccurrence> Upcoming);

internal sealed class CalendarSchedule(ICalendarProvider provider, TimeProvider clock)
{
    internal static readonly TimeZoneInfo DisplayZone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Melbourne");
    private const int WindowDays = 7;

    public async ValueTask<CalendarSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, DisplayZone).DateTime);
        var tomorrow = date.AddDays(1);
        var endDate = date.AddDays(WindowDays);
        var todayStart = Midnight(date);
        var todayEnd = Midnight(tomorrow);
        var windowEnd = Midnight(endDate);
        var feed = await provider.ReadAsync(date, endDate, DisplayZone, cancellationToken);

        if (feed.Availability != CalendarAvailability.Available)
            return new(feed.Availability == CalendarAvailability.Loading ? "loading" : "unavailable",
                DisplayZone.Id, date, endDate, [], []);

        var today = new List<CalendarOccurrence>();
        var upcoming = new List<CalendarOccurrence>();
        foreach (var occurrence in feed.Occurrences.OrderBy(StartInstant).ThenBy(item => item.Id, StringComparer.Ordinal))
        {
            switch (occurrence)
            {
                case AllDayCalendarOccurrence allDay when allDay.StartDate < allDay.EndDateExclusive:
                    if (allDay.StartDate <= date && allDay.EndDateExclusive > date)
                        today.Add(allDay);
                    if (allDay.StartDate >= tomorrow && allDay.StartDate < endDate)
                        upcoming.Add(allDay);
                    break;
                case TimedCalendarOccurrence timed when timed.Start < timed.End:
                    var displayed = timed with
                    {
                        Start = TimeZoneInfo.ConvertTime(timed.Start, DisplayZone),
                        End = TimeZoneInfo.ConvertTime(timed.End, DisplayZone)
                    };
                    if (timed.Start < todayEnd && timed.End > todayStart)
                        today.Add(displayed);
                    if (timed.Start >= now && timed.Start < windowEnd)
                        upcoming.Add(displayed);
                    break;
            }
        }

        return new(today.Count == 0 && upcoming.Count == 0 ? "empty" : "available",
            DisplayZone.Id, date, endDate, today, upcoming);
    }

    private static DateTimeOffset StartInstant(CalendarOccurrence occurrence) => occurrence switch
    {
        AllDayCalendarOccurrence allDay => Midnight(allDay.StartDate),
        TimedCalendarOccurrence timed => timed.Start,
        _ => throw new ArgumentOutOfRangeException(nameof(occurrence))
    };

    private static DateTimeOffset Midnight(DateOnly date) =>
        new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), DisplayZone));
}
