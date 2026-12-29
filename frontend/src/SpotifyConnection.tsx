import type { IntegrationStatusSnapshot } from './api';

const loopbackOrigin = 'http://127.0.0.1:5080';
const authorizationPath = '/api/integrations/spotify';

export function SpotifyConnection({ status, disconnect = false }: {
  status: IntegrationStatusSnapshot;
  disconnect?: boolean;
}) {
  if (status.spotifyAuthorization !== 'configured') {
    return <p>Spotify authorization is not configured. Ask the device owner to set up Spotify on the backend.</p>;
  }
  if (status.spotify === 'error') {
    return <p>Spotify credential storage is unavailable. Ask the device owner to check access to the credential store.</p>;
  }

  const origin = window.location.origin;
  const localDashboard = origin === loopbackOrigin
    || (import.meta.env.DEV && origin === 'http://127.0.0.1:5173');
  if (!status.spotifyLoopbackAvailable || !localDashboard) {
    return <p>Open the dashboard at 127.0.0.1:5080, or forward that loopback port over SSH from a MacBook.</p>;
  }

  return (
    <a className="spotify-connection__action" href={loopbackOrigin + authorizationPath}>
      {disconnect ? 'Disconnect Spotify' : 'Connect Spotify'}
    </a>
  );
}
