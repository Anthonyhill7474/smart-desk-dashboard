import { useLayoutEffect, useRef } from 'react';
import { type CalendarOccurrence, type CalendarSnapshot } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { SubviewNavigation } from './SubviewNavigation';
import { type CalendarView } from './useCalendar';

export type CalendarSubview = 'day' | 'week';

const longDate = new Intl.DateTimeFormat(undefined, { dateStyle: 'full', timeZone: 'UTC' });
const shortDate = new Intl.DateTimeFormat(undefined, { day: 'numeric', month: 'short', timeZone: 'UTC' });
const weekday = new Intl.DateTimeFormat(undefined, { weekday: 'short', timeZone: 'UTC' });
const fullWeekday = new Intl.DateTimeFormat(undefined, { weekday: 'long', timeZone: 'UTC' });
const monthYear = new Intl.DateTimeFormat(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' });

function addDays(date: string, count: number) {
  const result = new Date(date);
  result.setUTCDate(result.getUTCDate() + count);
  return result.toISOString().slice(0, 10);
}

function eventsForDay(occurrences: CalendarOccurrence[], date: string) {
  return occurrences.filter(event => {
    if (event.kind === 'allDay') return event.startDate <= date && event.endDateExclusive > date;
    // The API sends both endpoints in the calendar zone, including their local offsets.
    // An event ending at midnight does not run into that calendar date.
    const endDate = event.end.slice(0, 10);
    const endsAtMidnight = /^T00:00:00(?:\.0+)?(?:[+-]|Z)/.test(event.end.slice(10));
    return event.start.slice(0, 10) <= date && (endDate > date || (endDate === date && !endsAtMidnight));
  });
}

function eventTime(event: CalendarOccurrence, zone: string, date?: string) {
  if (event.kind === 'allDay') {
    return date ? 'All day' : `All day · ${shortDate.format(new Date(event.startDate))}`;
  }
  const clock = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone: zone });
  const start = clock.format(new Date(event.start));
  if (!date) return `${shortDate.format(new Date(event.start.slice(0, 10)))} · ${start}`;
  return event.start.slice(0, 10) < date ? 'Continues' : start;
}

function eventRange(event: CalendarOccurrence, zone: string) {
  if (event.kind === 'allDay') return 'All day';
  const daysDiffer = event.start.slice(0, 10) !== event.end.slice(0, 10);
  const formatter = new Intl.DateTimeFormat(undefined, {
    ...(daysDiffer ? { day: 'numeric', month: 'short' } : {}),
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone: zone,
  });
  return `${formatter.format(new Date(event.start))} – ${formatter.format(new Date(event.end))}`;
}

function CalendarStatus({ calendar }: { calendar: CalendarView }) {
  if (calendar.status === 'ready') return null;
  const previous = calendar.lastSuccess;
  const message = calendar.status === 'loading' ? 'Loading calendar…'
    : calendar.status === 'unavailable' ? 'Calendar unavailable.' : 'Could not load the calendar.';
  return (
    <div className="calendar__feedback">
      {previous && <p role="status">Calendar data is stale. Last updated{' '}
        <time dateTime={previous.readAt.toISOString()}>
          {new Intl.DateTimeFormat(undefined, {
            dateStyle: 'short', timeStyle: 'short', timeZone: previous.snapshot.displayTimeZone,
          }).format(previous.readAt)}
        </time>.
      </p>}
      {calendar.status === 'loading'
        ? <LoadingState message={message} /> : <ErrorState message={message} onRetry={calendar.retry} />}
    </div>
  );
}

function NextEvent({ snapshot, event, readAt }: {
  snapshot: CalendarSnapshot;
  event: CalendarOccurrence;
  readAt?: Date;
}) {
  const minutes = readAt && event.kind === 'timed' ? Math.ceil((Date.parse(event.start) - readAt.getTime()) / 60_000) : 0;
  return (
    <>
      <p className="calendar__next-time">{eventTime(event, snapshot.displayTimeZone)}</p>
      <p className="calendar__next-title">{event.title}</p>
      {minutes > 0 && minutes < 1440 && <p>Starts in {minutes} min</p>}
    </>
  );
}

export function CalendarSummary({ calendar }: { calendar: CalendarView }) {
  const snapshot = calendar.lastSuccess?.snapshot;
  const next = snapshot?.upcoming[0];
  return (
    <section aria-label="Next event" className="calendar-summary">
      <h2>Next event</h2>
      <CalendarStatus calendar={calendar} />
      {snapshot && (next ? <NextEvent snapshot={snapshot} event={next}
        readAt={calendar.status === 'ready' ? calendar.lastSuccess?.readAt : undefined} />
        : <EmptyState message="No upcoming events in the next seven days." />)}
      {snapshot && <p className="calendar__footer">Sample calendar</p>}
    </section>
  );
}

type CalendarPageProps = {
  calendar: CalendarView;
  subview: CalendarSubview;
  onSelectSubview: (view: CalendarSubview) => void;
  selectedDate?: string;
  onSelectDate: (date: string) => void;
  scrollSteps?: number;
};

export function CalendarPage({
  calendar, subview, onSelectSubview, selectedDate, onSelectDate, scrollSteps,
}: CalendarPageProps) {
  const scrolling = useRef<HTMLDivElement>(null);
  const previousSteps = useRef(scrollSteps);
  const focusAgenda = useRef(false);
  useLayoutEffect(() => {
    if (subview === 'day' && focusAgenda.current) {
      focusAgenda.current = false;
      scrolling.current?.focus({ preventScroll: true });
    }
  }, [subview]);
  useLayoutEffect(() => {
    const before = previousSteps.current;
    previousSteps.current = scrollSteps;
    if (scrolling.current && scrollSteps !== undefined && before !== undefined) {
      scrolling.current.scrollTop += (scrollSteps - before) * 72;
    }
  }, [scrollSteps]);

  const snapshot = calendar.lastSuccess?.snapshot;
  const date = snapshot && selectedDate && selectedDate >= snapshot.date && selectedDate < snapshot.endDateExclusive
    ? selectedDate : snapshot?.date;
  const lastDate = snapshot && addDays(snapshot.date, 6);
  const heading = subview === 'week' && snapshot && lastDate
    ? shortDate.formatRange(new Date(snapshot.date), new Date(lastDate))
    : date && date !== snapshot?.date ? longDate.format(new Date(date)) : 'Your day';
  const occurrences = snapshot ? [...new Map(
    [...snapshot.today, ...snapshot.upcoming].map(event => [event.id, event]),
  ).values()] : [];

  function eventList(events: CalendarOccurrence[], day: string, zone: string, compact: boolean) {
    if (events.length === 0) return <p>No events</p>;
    return (
      <ul className="calendar__events">
        {events.map(event => (
          <li key={event.id} className="calendar__event">
            <span className="calendar__event-time">{eventTime(event, zone, day)}</span>
            <div>
              <strong>{event.title}</strong>
              {!compact && event.kind === 'timed' && <div>{eventRange(event, zone)}</div>}
            </div>
          </li>
        ))}
      </ul>
    );
  }

  const next = snapshot?.upcoming[0];
  const dayEvents = date ? eventsForDay(occurrences, date) : [];
  const dayContent = snapshot && date && (
    <div key={date} ref={subview === 'day' ? scrolling : undefined} className="calendar__scroll calendar__day"
      role="region" aria-label="Day agenda" tabIndex={0} data-subview-scroll>
      <aside className="dashboard-panel calendar__date">
        <p>{monthYear.format(new Date(date))}</p>
        <time dateTime={date} aria-label={longDate.format(new Date(date))}>{Number(date.slice(8))}</time>
        <p>{fullWeekday.format(new Date(date))}</p>
        <p>{dayEvents.length} {dayEvents.length === 1 ? 'event' : 'events'}</p>
        {date === snapshot.date && <div className="calendar__upcoming">
          <h2>Up next</h2>
          {next ? <NextEvent snapshot={snapshot} event={next}
            readAt={calendar.status === 'ready' ? calendar.lastSuccess?.readAt : undefined} />
            : <p>No upcoming events in the next seven days.</p>}
        </div>}
      </aside>
      <section aria-label="Agenda">
        <h2>Agenda</h2>
        {dayEvents.length ? eventList(dayEvents, date, snapshot.displayTimeZone, false)
          : <EmptyState message="No events on this day." />}
      </section>
    </div>
  );

  const weekContent = snapshot && (
    <div ref={subview === 'week' ? scrolling : undefined} className="calendar__scroll calendar__week"
      role="region" aria-label="Week overview" tabIndex={0} data-subview-scroll>
      {Array.from({ length: 7 }, (_, offset) => {
        const day = addDays(snapshot.date, offset);
        return (
          <section key={day} aria-label={longDate.format(new Date(day))} className="dashboard-panel calendar__column"
            data-today={day === snapshot.date || undefined}>
            <button type="button" aria-label={`Open agenda for ${longDate.format(new Date(day))}`}
              onClick={() => {
                focusAgenda.current = true;
                onSelectDate(day);
              }}>
              <span>{weekday.format(new Date(day))}</span>
              <span>{Number(day.slice(8))}</span>
            </button>
            {eventList(eventsForDay(occurrences, day), day, snapshot.displayTimeZone, true)}
          </section>
        );
      })}
    </div>
  );

  return (
    <div className="calendar">
      <SubviewNavigation heading={<div><p className="calendar__label">Calendar</p><h1>{heading}</h1></div>}
        label="Calendar views" activeId={subview} onSelect={onSelectSubview}
        feedback={<CalendarStatus calendar={calendar} />}
        views={[
          { id: 'day', label: 'Day', content: dayContent },
          { id: 'week', label: 'Week', content: weekContent },
        ]}
      />
      {snapshot && <p className="calendar__footer">Sample calendar · All times {snapshot.displayTimeZone}</p>}
    </div>
  );
}
