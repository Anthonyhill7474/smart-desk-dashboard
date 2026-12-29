import { useEffect, useState } from 'react';
import { getHealth, getPlayback, getTasks, playbackErrorMessage, type DashboardPage, type LocalTask, type PlaybackSnapshot } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { FocusSummary } from './ProductivityPage';
import { CalendarSummary } from './CalendarPage';
import { PrioritySummary } from './DailyPriorities';
import { type CalendarView } from './useCalendar';

import { FitnessSummary } from './FitnessPage';
import type { FitnessView } from './useFitness';
import { InvestmentSummary } from './InvestmentsPage';
import type { InvestmentView } from './useInvestments';
import { WeatherSummary } from './WeatherPage';
import type { WeatherView } from './useWeather';

type HealthState = 'loading' | 'healthy' | 'unavailable';

type HomePageProps = {
  pages: DashboardPage[];
  navigationPending: boolean;
  onSelectPage: (pageId: string) => void;
  isHardwareAvailable?: boolean;
  refreshVersion?: number;
  focusRefreshVersion?: number;
  calendar?: CalendarView;
  weather?: WeatherView;
  fitness?: FitnessView;
  investments?: InvestmentView;
};

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'full' });
const timeFormat = new Intl.DateTimeFormat(undefined, { timeStyle: 'medium' });

function HomeClock() {
  const [now, setNow] = useState(() => new Date());

  useEffect(() => {
    const interval = setInterval(() => setNow(new Date()), 1000);
    return () => clearInterval(interval);
  }, []);

  return (
    <time className="home__clock" dateTime={now.toISOString()}>
      <span className="home__time">{timeFormat.format(now)}</span>
      <span className="home__date">{dateFormat.format(now)}</span>
    </time>
  );
}

function PlaybackSummary({ refreshVersion }: { refreshVersion: number }) {
  const [playback, setPlayback] = useState<PlaybackSnapshot | string>();

  useEffect(() => {
    const controller = new AbortController();
    let trackEnd: ReturnType<typeof setTimeout> | undefined;

    async function readPlayback() {
      try {
        const snapshot = await getPlayback(controller.signal);
        if (controller.signal.aborted) return;
        setPlayback(snapshot);
        if (!snapshot.isReadOnly && !snapshot.isSpotify && snapshot.isPlaying && snapshot.track && snapshot.progressMs < snapshot.track.durationMs) {
          trackEnd = setTimeout(readPlayback, snapshot.track.durationMs - snapshot.progressMs);
        }
      } catch (error) {
        if (!controller.signal.aborted) setPlayback(playbackErrorMessage(error));
      }
    }

    void readPlayback();
    return () => {
      controller.abort();
      clearTimeout(trackEnd);
    };
  }, [refreshVersion]);

  if (!playback) return <LoadingState message="Loading playback…" />;
  if (typeof playback === 'string') return <ErrorState message={playback} />;
  if (!playback.track) return <EmptyState message="No track is playing." />;

  const { track, isPlaying, isSpotify } = playback;
  return (
    <>
      <p className="home__track">{track.title}</p>
      <p>{track.artist}</p>
      <p>{isPlaying ? 'Playing' : 'Paused'}{!isSpotify && ' · Sample playback'}</p>
    </>
  );
}

function TaskSummary() {
  const [tasks, setTasks] = useState<LocalTask[] | 'unavailable'>();

  useEffect(() => {
    const controller = new AbortController();
    getTasks(controller.signal).then(result => {
      if (!controller.signal.aborted) setTasks(result);
    }, () => {
      if (!controller.signal.aborted) setTasks('unavailable');
    });
    return () => controller.abort();
  }, []);

  if (!tasks) return <LoadingState message="Loading tasks…" />;
  if (tasks === 'unavailable') return <ErrorState message="Tasks unavailable." />;
  if (tasks.length === 0) return <EmptyState message="No tasks yet." />;

  const completed = tasks.filter(task => task.isCompleted).length;
  const open = tasks.length - completed;
  return <p>{open} open {open === 1 ? 'task' : 'tasks'} · {completed} completed</p>;
}

export function HomePage({
  pages, navigationPending, onSelectPage, isHardwareAvailable, refreshVersion = 0, focusRefreshVersion = 0,
  calendar, weather, fitness, investments,
}: HomePageProps) {
  const [health, setHealth] = useState<HealthState>('loading');

  useEffect(() => {
    if (health !== 'loading') {
      return;
    }

    const controller = new AbortController();

    getHealth(controller.signal).then(({ status }) => {
      if (!controller.signal.aborted) {
        setHealth(status);
      }
    }, () => {
      if (!controller.signal.aborted) {
        setHealth('unavailable');
      }
    });

    return () => controller.abort();
  }, [health]);

  return (
    <div className="home">
      <header className="home__header">
        <h1>Smart Desk Dashboard</h1>
        <div className="home__status">
          {health === 'loading' && <LoadingState message="Checking backend health…" />}
          {health === 'unavailable' && (
            <ErrorState message="Backend health unavailable." onRetry={() => setHealth('loading')} />
          )}
          {health === 'healthy' && <p role="status">Backend: {health}</p>}
          <p role="status">
            Hardware: {isHardwareAvailable === undefined ? 'unknown' : isHardwareAvailable ? 'available' : 'unavailable'}
          </p>
        </div>
        <HomeClock />
      </header>
      <nav className="home__modules" aria-label="Modules">
        {pages.filter(page => page.id !== 'home').map(({ id, label }) => (
          <div key={id} className="dashboard-panel home__module">
            <button type="button" disabled={navigationPending} onClick={() => onSelectPage(id)}>
              {label}
            </button>
            {id === 'spotify' && <PlaybackSummary refreshVersion={refreshVersion} />}
            {id === 'calendar' && (calendar ? <CalendarSummary calendar={calendar} />
              : <EmptyState message="Calendar unavailable." />)}
            {id === 'weather' && (weather ? <WeatherSummary weather={weather} />
              : <EmptyState message="Weather unavailable." />)}
            {id === 'fitness' && fitness && <FitnessSummary fitness={fitness} />}
            {id === 'investments' && investments && <InvestmentSummary investments={investments} />}
            {id === 'productivity' && (
              <>
                <FocusSummary refreshVersion={focusRefreshVersion} />
                <TaskSummary />
                <PrioritySummary />
              </>
            )}
          </div>
        ))}
      </nav>
      <div className="home__availability">
        {!pages.some(page => page.id === 'calendar') && <EmptyState message="Calendar unavailable." />}
        {!pages.some(page => page.id === 'weather') && <EmptyState message="Weather unavailable." />}
      </div>
    </div>
  );
}
