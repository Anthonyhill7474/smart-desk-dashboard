import { useEffect, useState } from 'react';
import { getHealth } from './api';
import { ErrorState, LoadingState } from './DashboardStates';

type HealthState = 'loading' | 'healthy' | 'unavailable';

export function HomePage() {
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
    <>
      <h1>Smart Desk Dashboard</h1>
      <div className="dashboard__health">
        {health === 'loading' && <LoadingState message="Checking backend health…" />}
        {health === 'unavailable' && (
          <ErrorState message="Backend health unavailable." onRetry={() => setHealth('loading')} />
        )}
        {health === 'healthy' && <p role="status">Backend: {health}</p>}
      </div>
    </>
  );
}
