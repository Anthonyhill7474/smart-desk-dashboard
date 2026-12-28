import { useEffect, useState } from 'react';
import { getHealth } from './api';

export function App() {
  const [health, setHealth] = useState('Checking backend health…');

  useEffect(() => {
    const controller = new AbortController();

    getHealth(controller.signal).then(({ status }) => {
      if (!controller.signal.aborted) {
        setHealth(`Backend: ${status}`);
      }
    }, () => {
      if (!controller.signal.aborted) {
        setHealth('Backend health unavailable.');
      }
    });

    return () => controller.abort();
  }, []);

  return (
    <main>
      <h1>Smart Desk Dashboard</h1>
      <p role="status">{health}</p>
    </main>
  );
}
