import type { DailyWeather, WeatherReading } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { SubviewNavigation } from './SubviewNavigation';
import type { WeatherView } from './useWeather';

export type WeatherSubview = 'today' | 'week';

const forecastDate = new Intl.DateTimeFormat(undefined, { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' });

function WeatherUpdate({ weather }: { weather: WeatherView }) {
  const { reading, status } = weather;
  if (!reading) return null;
  const updated = new Intl.DateTimeFormat(undefined, {
    dateStyle: 'short', timeStyle: 'short', timeZone: reading.location.timeZone,
  });
  return (
    <p className="weather__update" role="status">
      {status === 'available' ? 'Updated ' : 'Stale · Last updated '}
      <time dateTime={reading.lastUpdatedAt}>{updated.format(new Date(reading.lastUpdatedAt))}</time>
    </p>
  );
}

function WeatherFeedback({ weather }: { weather: WeatherView }) {
  if (weather.status === 'stale') {
    return <ErrorState message="Could not refresh the forecast." onRetry={weather.retry} />;
  }
  if (weather.status === 'loading') return <LoadingState message="Loading weather…" />;
  if (weather.status === 'unavailable') return <ErrorState message="Weather unavailable." onRetry={weather.retry} />;
  if (weather.status === 'error') return <ErrorState message="Could not load weather." onRetry={weather.retry} />;
  return null;
}

export function WeatherSummary({ weather }: { weather: WeatherView }) {
  const { reading } = weather;
  const current = reading?.forecast.current;
  return (
    <section className="weather-summary" aria-label="Weather summary">
      <WeatherFeedback weather={weather} />
      {reading && (
        <>
          {current
            ? <p><strong>{current.temperatureCelsius} °C</strong> · {reading.location.name} · {current.conditions}</p>
            : <EmptyState message="No current weather conditions." />}
          <WeatherUpdate weather={weather} />
          <p className="weather__attribution">{reading.forecast.attribution}</p>
        </>
      )}
    </section>
  );
}

function DailyForecast({ days, today }: { days: DailyWeather[]; today?: string }) {
  if (days.length === 0) return <EmptyState message="No daily forecast." />;
  return (
    <ul className="weather__daily">
      {days.map(day => (
        <li key={day.date}>
          <div>
            <strong><time dateTime={day.date}>{forecastDate.format(new Date(day.date))}</time>
              {day.date === today && ' · Today'}
            </strong>
            <div className="weather__detail">{day.conditions} · Rain {day.precipitationProbabilityPercent}%</div>
          </div>
          <div className="weather__range">High {day.highCelsius}° · Low {day.lowCelsius}°</div>
        </li>
      ))}
    </ul>
  );
}

function TodayForecast({ reading }: { reading: WeatherReading }) {
  const { current, hourly, daily } = reading.forecast;
  const date = current?.observedAt.slice(0, 10);
  const today = daily.find(day => day.date === date);
  const clock = new Intl.DateTimeFormat(undefined, {
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone: reading.location.timeZone,
  });
  return (
    <div className="weather__today">
      <section className="dashboard-panel weather__panel" aria-label="Current conditions">
        <h2>Current conditions</h2>
        {current ? <>
          <p className="weather__temperature">{current.temperatureCelsius}<span> °C</span></p>
          <p className="weather__conditions">{current.conditions}</p>
          {today && <>
            <p className="weather__range">High {today.highCelsius}° · Low {today.lowCelsius}°</p>
            <p className="weather__detail">Rain today {today.precipitationProbabilityPercent}%</p>
          </>}
        </> : <EmptyState message="No current weather conditions." />}
      </section>
      <div className="dashboard-panel weather__panel">
        <section aria-label="Hourly forecast">
          <h2>Next 6 hours</h2>
          {hourly.length === 0 ? <EmptyState message="No hourly forecast." /> : (
            <ul className="weather__hourly">
              {hourly.slice(0, 6).map(hour => (
                <li key={hour.time}>
                  <time className="weather__detail" dateTime={hour.time}>{clock.format(new Date(hour.time))}</time>
                  <strong>{hour.temperatureCelsius}°</strong>
                  <span className="weather__detail">{hour.conditions}</span>
                  <span className="weather__detail">Rain {hour.precipitationProbabilityPercent}%</span>
                </li>
              ))}
            </ul>
          )}
        </section>
        <section className="weather__extended" aria-label="Extended forecast">
          <h2>Extended forecast</h2>
          <DailyForecast days={daily.filter(day => day.date !== date).slice(0, 3)} />
        </section>
      </div>
    </div>
  );
}

export function WeatherPage({ weather, subview, onSelectSubview }: {
  weather: WeatherView;
  subview: WeatherSubview;
  onSelectSubview: (view: WeatherSubview) => void;
}) {
  const { reading } = weather;
  const location = reading?.location.name;
  return (
    <div className="weather">
      <SubviewNavigation label="Weather views" activeId={subview} onSelect={onSelectSubview}
        heading={(
          <div className="weather__heading">
            {(location || subview === 'week') && (
              <p>{subview === 'week' && location ? `Weather · ${location}` : 'Weather'}</p>
            )}
            <h1>{subview === 'week' ? 'Seven-day forecast' : location ?? 'Weather'}</h1>
            <WeatherUpdate weather={weather} />
          </div>
        )}
        feedback={weather.status !== 'available' && (
          <div className="weather__feedback"><WeatherFeedback weather={weather} /></div>
        )}
        views={[
          { id: 'today', label: 'Today', content: reading && <TodayForecast reading={reading} /> },
          { id: 'week', label: 'Week', content: reading && (
            <section className="dashboard-panel weather__panel" aria-label="Daily forecast">
              <DailyForecast days={reading.forecast.daily} today={reading.forecast.current?.observedAt.slice(0, 10)} />
            </section>
          ) },
        ]}
      />
      {reading && <p className="weather__attribution">{reading.forecast.attribution}</p>}
    </div>
  );
}
