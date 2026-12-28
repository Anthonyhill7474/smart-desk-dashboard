import { useEffect, useState } from 'react';
import { getIntegrationStatus, type IntegrationStatusSnapshot } from './api';

const spotifyLabels: Record<IntegrationStatusSnapshot['spotify'], string> = {
  disconnected: 'Disconnected',
  configured: 'Configured',
  loading: 'Loading…',
  available: 'Available',
  stale: 'Stale',
  error: 'Error',
};

export function IntegrationStatusPanel() {
  const [status, setStatus] = useState<IntegrationStatusSnapshot['spotify'] | 'pending' | 'unavailable'>('pending');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    getIntegrationStatus(controller.signal).then(snapshot => {
      if (!controller.signal.aborted) setStatus(snapshot.spotify);
    }, () => {
      if (!controller.signal.aborted) setStatus('unavailable');
    });
    return () => controller.abort();
  }, [attempt]);

  return (
    <section aria-labelledby="integration-status-heading">
      <h2 id="integration-status-heading">Integrations</h2>
      <dl className="device-settings">
        <dt id="spotify-integration-label">Spotify</dt>
        <dd>
          <span role="status" aria-labelledby="spotify-integration-label">
            {status === 'pending' ? 'Loading…' : status === 'unavailable' ? 'Status unavailable' : spotifyLabels[status]}
          </span>
        </dd>
      </dl>
      <button type="button" disabled={status === 'pending'} onClick={() => {
        setStatus('pending');
        setAttempt(current => current + 1);
      }}>Refresh integration status</button>
    </section>
  );
}
