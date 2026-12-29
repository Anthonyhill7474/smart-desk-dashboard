import { useEffect, useState } from 'react';
import {
  ApiError, getPlayback, getPlaybackDevices, playbackErrorMessage, selectPlaybackDevice, sendPlaybackAction,
  setPlaybackVolume, type PlaybackAction, type PlaybackDevice, type PlaybackSnapshot,
  type IntegrationStatusSnapshot,
} from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { SubviewNavigation } from './SubviewNavigation';
import { SpotifyConnection } from './SpotifyConnection';
import { getLyricsFixture, lyricsRefreshMs, lyricsTimingMaxAgeMs, LyricsUnavailable, SpotifyLyrics } from './SpotifyLyrics';
import { useControlRefresh } from './useControlRefresh';
import { useIntegrationStatus } from './useIntegrationStatus';

type PlaybackRequest = { action: PlaybackAction } | { volume: number } | { deviceId: string } | null;
export type SpotifySubview = 'playing' | 'lyrics' | 'devices';

type SpotifyPageProps = {
  refreshVersion?: number;
  subview: SpotifySubview;
  onSelectSubview: (view: SpotifySubview) => void;
};

const deviceSelectionUnavailable = 'Device selection is unavailable.';

function formatPosition(milliseconds: number) {
  const seconds = Math.floor(milliseconds / 1000);
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

function PlaybackArtwork({ url, spotify }: { url: string | null; spotify?: boolean }) {
  const [failed, setFailed] = useState(false);

  return (
    <div className={spotify ? 'playback__artwork playback__artwork--spotify' : 'playback__artwork'}>
      {url && !failed
        ? <img src={url} alt="Album artwork" referrerPolicy="no-referrer" onError={() => setFailed(true)} />
        : <span>Artwork unavailable</span>}
    </div>
  );
}

function DeviceChooser({ disabled, onSelect }: { disabled: boolean; onSelect: (id: string) => void }) {
  const [version, setVersion] = useState(0);
  const [devices, setDevices] = useState<PlaybackDevice[] | string>();
  const [selection, setSelection] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    getPlaybackDevices(controller.signal).then(result => {
      if (!controller.signal.aborted) setDevices(result);
    }, error => {
      if (!controller.signal.aborted) setDevices(playbackErrorMessage(error));
    });
    return () => controller.abort();
  }, [version]);

  function reload() {
    setDevices(undefined);
    setSelection('');
    setVersion(current => current + 1);
  }

  if (!devices) return <LoadingState message="Loading devices…" />;
  if (typeof devices === 'string') return <ErrorState message={devices} onRetry={reload} />;

  const canSwitch = devices.some(device => device.id === selection && device.isSelectable && !device.isActive);
  return (
    <>
      {devices.length === 0 ? <EmptyState message={`No playback devices are available. ${deviceSelectionUnavailable}`} /> : (
        <div className="playback__controls">
          <label htmlFor="playback-device">Playback device</label>
          <select id="playback-device" value={selection} disabled={disabled}
            onChange={event => setSelection(event.target.value)}>
            <option value="">Choose a device</option>
            {devices.map((device, index) => (
              <option key={index} value={device.id ?? ''} disabled={!device.isSelectable || device.isActive}>
                {device.name}{device.isActive ? ' (current)' : ''}{!device.isSelectable ? ' (unsupported)' : ''}
              </option>
            ))}
          </select>
          <button type="button" disabled={disabled || !canSwitch} onClick={() => onSelect(selection)}>Switch device</button>
        </div>
      )}
      <button type="button" disabled={disabled} onClick={reload}>Refresh devices</button>
    </>
  );
}

export function SpotifyPage(props: SpotifyPageProps) {
  const { status } = useIntegrationStatus();
  const connection = typeof status === 'object' && status.spotifyPlaybackSelected ? status : undefined;
  if (connection && (connection.spotifyAuthorization !== 'configured' || connection.spotify !== 'available')) {
    return (
      <section aria-labelledby="spotify-title">
        <h1 id="spotify-title">Spotify</h1>
        <div className="spotify-panel">
          {connection.spotify === 'loading' ? <LoadingState message="Checking Spotify authorization…" /> : (
            <>
              <h2>Spotify is disconnected</h2>
              <p role="status">Authorization is required to use Spotify playback.</p>
              <SpotifyConnection status={connection} />
            </>
          )}
        </div>
      </section>
    );
  }
  return <SpotifyPlayback {...props} connection={connection} />;
}

function SpotifyPlayback({ refreshVersion = 0, subview, onSelectSubview, connection }:
  SpotifyPageProps & { connection?: IntegrationStatusSnapshot }) {
  const [request, setRequest] = useState<{ command: PlaybackRequest }>({ command: null });
  const [snapshot, setSnapshot] = useState<PlaybackSnapshot>();
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');
  const [readError, setReadError] = useState<string>();
  const [actionError, setActionError] = useState<string>();
  const [progress, setProgress] = useState({ position: 0, sampledAt: 0, observedAt: 0 });

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    const { command } = request;
    const result = !command ? getPlayback(signal)
      : 'action' in command ? sendPlaybackAction(command.action, signal)
      : 'volume' in command ? setPlaybackVolume(command.volume, signal)
      : selectPlaybackDevice(command.deviceId, signal);

    result.then(playback => {
      if (signal.aborted) return;
      setSnapshot(playback);
      const sampledAt = performance.now();
      setProgress({ position: playback.progressMs, sampledAt, observedAt: sampledAt });
      setStatus('ready');
      setReadError(undefined);
      if (command && 'deviceId' in command) onSelectSubview('playing');
    }, error => {
      if (signal.aborted) return;
      const message = playbackErrorMessage(error);
      const type = error instanceof ApiError ? error.problemType : undefined;
      if (command) {
        setActionError(message);
        if (type === 'urn:smartdesk:playback:unsupported' || type === 'urn:smartdesk:playback:device-unavailable') {
          setStatus('ready');
          return;
        }
      } else {
        setReadError(message);
      }
      setSnapshot(current => current?.isSpotify || current?.isReadOnly ? undefined : current);
      setStatus('unavailable');
    });

    return () => controller.abort();
  }, [request, onSelectSubview]);

  const duration = snapshot?.track?.durationMs ?? 0;
  const isPlaying = Boolean(snapshot?.isPlaying && progress.position < duration);
  const canPause = snapshot?.isSpotify ? snapshot.isPlaying : isPlaying;
  const lyrics = getLyricsFixture(snapshot);
  const lyricsOpen = subview === 'lyrics' && Boolean(lyrics);
  const staleLyrics = progress.observedAt - progress.sampledAt >= lyricsTimingMaxAgeMs;

  useEffect(() => {
    if ((!isPlaying && !lyricsOpen) || !snapshot) return;

    const interval = setInterval(() => {
      const observedAt = performance.now();
      setProgress(current => ({
        ...current, observedAt,
        position: snapshot.isPlaying
          ? Math.min(duration, snapshot.progressMs + Math.max(0, observedAt - current.sampledAt))
          : current.position,
      }));
    }, 250);

    return () => clearInterval(interval);
  }, [isPlaying, lyricsOpen, snapshot, duration]);

  useEffect(() => {
    if (!lyricsOpen || status !== 'ready') return;
    const timer = setTimeout(() => {
      setStatus('loading');
      setRequest({ command: null });
    }, lyricsRefreshMs);
    return () => clearTimeout(timer);
  }, [lyricsOpen, status, snapshot]);

  function requestPlayback(command: PlaybackRequest = null, clearError = true) {
    if (clearError) setActionError(undefined);
    setStatus('loading');
    setRequest({ command });
  }

  const controlsDisabled = status !== 'ready';
  const volume = snapshot?.volume ?? null;
  const error = readError ?? actionError;
  useControlRefresh(refreshVersion, status === 'loading', () => requestPlayback(null, false));

  const volumeControls = volume === null ? null
    : snapshot?.isReadOnly || (snapshot?.isSpotify && !snapshot.canChangeVolume)
      ? <p>Volume {volume}%</p>
      : <div className="playback__controls" role="group" aria-label="Volume controls">
          <button type="button" aria-label="Lower volume" disabled={controlsDisabled || volume === 0}
            onClick={() => requestPlayback({ volume: Math.max(0, volume - 5) })}>−</button>
          <span>Volume {volume}%</span>
          <button type="button" aria-label="Raise volume" disabled={controlsDisabled || volume === 100}
            onClick={() => requestPlayback({ volume: Math.min(100, volume + 5) })}>+</button>
        </div>;
  const authorizationRequired = connection && error === 'Spotify is disconnected.';
  const togglePlayback = (
    <button className="playback__toggle" type="button" disabled={controlsDisabled}
      onClick={() => requestPlayback({ action: canPause ? 'pause' : 'play' })}>
      {canPause ? 'Pause' : 'Play'}
    </button>
  );

  const playback = snapshot && (
    <div className="playback">
      <PlaybackArtwork key={snapshot.track?.artworkUrl} url={snapshot.track?.artworkUrl ?? null}
        spotify={snapshot.isSpotify || snapshot.isReadOnly} />
      <div className="playback__details">
        {snapshot.track ? (
          <>
            <p className="playback__status">{isPlaying ? 'Playing' : 'Paused'} · {snapshot.device ?? 'No playback device'}</p>
            <h2>{snapshot.track.spotifyUrl
              ? <a href={snapshot.track.spotifyUrl} target="_blank" rel="noreferrer">{snapshot.track.title}</a>
              : snapshot.track.title}</h2>
            <p className="playback__artist">{snapshot.track.artist}</p>
            <p className="playback__album">{snapshot.track.album}</p>
            <progress aria-label="Playback progress" value={progress.position} max={duration} />
            <div className="playback__times">
              <span>{formatPosition(progress.position)}</span>
              <span>{formatPosition(duration)}</span>
            </div>
          </>
        ) : <EmptyState message="No track is playing." />}
        {!snapshot.isReadOnly && (snapshot.track || snapshot.isSpotify) && (
          <div className="playback__controls" role="group" aria-label="Playback controls">
            <button type="button" disabled={controlsDisabled}
              onClick={() => requestPlayback({ action: 'previous' })}>Previous</button>
            {togglePlayback}
            <button type="button" disabled={controlsDisabled}
              onClick={() => requestPlayback({ action: 'next' })}>Next</button>
          </div>
        )}
        {(snapshot.track || snapshot.isSpotify) && volumeControls}
        {snapshot.isSpotify && (
          <>
            {!snapshot.track && <p>{snapshot.device ?? 'No playback device'}</p>}
            {snapshot.isReadOnly && snapshot.device && <p>Playback controls are unavailable on this device.</p>}
          </>
        )}
      </div>
    </div>
  );

  const lyricsContent = (() => {
    if (status === 'unavailable') return <LyricsUnavailable timing="missing" />;
    if (!snapshot) return null;
    if (!lyrics || !snapshot.track) return <LyricsUnavailable />;
    if (staleLyrics) return <>
      <LyricsUnavailable timing="stale" />
      <button type="button" onClick={() => requestPlayback()}>Refresh playback</button>
    </>;
    return (
      <SpotifyLyrics key={snapshot.track.lyricsFixtureId} lines={lyrics} position={progress.position} playback={
        <>
          <PlaybackArtwork url={snapshot.track.artworkUrl} />
          <h2>{snapshot.track.title}</h2>
          <p>{snapshot.track.artist}</p>
          <progress aria-label="Playback progress" value={progress.position} max={duration} />
          <p className="playback__times">{formatPosition(progress.position)} / {formatPosition(duration)}</p>
          {!snapshot.isReadOnly && togglePlayback}
        </>
      } />
    );
  })();

  return (
    <section className="spotify-view" aria-labelledby="spotify-title">
      <SubviewNavigation
        heading={<h1 id="spotify-title">{subview === 'playing' ? 'Spotify' : subview === 'lyrics' ? 'Lyrics' : 'Playback devices'}</h1>}
        label="Spotify views"
        activeId={subview}
        onSelect={onSelectSubview}
        feedback={<>
          {status === 'loading' && !snapshot && <LoadingState message="Loading playback…" />}
          {error && <div className="spotify-feedback"><ErrorState message={error} onRetry={() => requestPlayback()} /></div>}
          {authorizationRequired && <div className="spotify-panel">
            <p>Authorization is required to use Spotify playback.</p>
            <SpotifyConnection status={connection} />
          </div>}
        </>}
        views={[
          { id: 'playing', label: 'Playing', content: playback },
          { id: 'lyrics', label: 'Lyrics', content: lyricsContent },
          {
            id: 'devices', label: 'Devices', content: snapshot && (
              <div className="spotify-devices">
                <section className="spotify-panel" aria-labelledby="spotify-current-device">
                  <h2 id="spotify-current-device">Current device</h2>
                  <p className="spotify-devices__name">{snapshot.device ?? 'No playback device'}</p>
                  {snapshot.isSpotify && volumeControls}
                </section>
                <section className="spotify-panel" aria-labelledby="spotify-available-devices">
                  <h2 id="spotify-available-devices">Available devices</h2>
                  {snapshot.isSpotify
                    ? <DeviceChooser disabled={controlsDisabled} onSelect={deviceId => requestPlayback({ deviceId })} />
                    : <EmptyState message={deviceSelectionUnavailable} />}
                </section>
              </div>
            ),
          },
        ]}
      />
    </section>
  );
}
