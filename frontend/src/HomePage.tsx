import { useEffect, useState } from 'react';
import { getHealth, type DashboardPage } from './api';
import { ErrorState, LoadingState } from './DashboardStates';

type HealthState = 'loading' | 'healthy' | 'unavailable';

type HomePageProps = {
  pages: DashboardPage[];
  navigationPending: boolean;
  onSelectPage: (pageId: string) => void;
  isHardwareAvailable?: boolean;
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

export function HomePage({ pages, navigationPending, onSelectPage, isHardwareAvailable }: HomePageProps) {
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
      <h1>Smart Desk Dashboard</h1>
      <HomeClock />
      <nav className="home__modules" aria-label="Modules">
        {pages.filter(page => page.id !== 'home').map(({ id, label }) => (
          <button key={id} type="button" disabled={navigationPending} onClick={() => onSelectPage(id)}>
            {label}
          </button>
        ))}
      </nav>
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
    </div>
  );
}
