import type { IntegrationStatusSnapshot } from './api';
import { SpotifyConnection } from './SpotifyConnection';
import { useIntegrationStatus } from './useIntegrationStatus';

const spotifyLabels: Record<IntegrationStatusSnapshot['spotify'], string> = {
  disconnected: 'Disconnected',
  configured: 'Configured',
  loading: 'Loading…',
  available: 'Available',
  stale: 'Stale',
  error: 'Error',
};

export function IntegrationStatusPanel() {
  const { status, refresh } = useIntegrationStatus();
  const showConnection = typeof status === 'object'
    && (status.spotifyAuthorization !== 'disabled' || status.spotifyPlaybackSelected);
  const connected = typeof status === 'object' && status.spotify === 'available';
  const label = status === 'pending' ? 'Loading…' : status === 'unavailable' ? 'Status unavailable'
    : showConnection && connected ? 'Connected'
    : showConnection && status.spotify === 'stale' ? 'Authorization required'
    : spotifyLabels[status.spotify];

  return (
    <section aria-labelledby="integration-status-heading">
      <h2 id="integration-status-heading">Integrations</h2>
      <dl className="device-settings">
        <dt id="spotify-integration-label">Spotify</dt>
        <dd>
          <span role="status" aria-labelledby="spotify-integration-label">
            {label}
          </span>
        </dd>
      </dl>
      <div className="integration-status__actions">
        {showConnection && status.spotify !== 'loading' && <SpotifyConnection status={status} disconnect={connected} />}
        <button type="button" disabled={status === 'pending'} onClick={refresh}>Refresh integration status</button>
      </div>
    </section>
  );
}
