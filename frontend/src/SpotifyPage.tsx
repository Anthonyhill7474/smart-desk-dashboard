import { useEffect, useState } from 'react';
import {
  ApiError, getPlayback, getPlaybackDevices, playbackErrorMessage, selectPlaybackDevice, sendPlaybackAction,
  setPlaybackVolume, type PlaybackAction, type PlaybackDevice, type PlaybackSnapshot,
} from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { SubviewNavigation } from './SubviewNavigation';
import { useControlRefresh } from './useControlRefresh';

type PlaybackRequest = { action: PlaybackAction } | { volume: number } | { deviceId: string } | null;
export type SpotifySubview = 'playing' | 'devices';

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

export function SpotifyPage({ refreshVersion = 0, subview, onSelectSubview }: SpotifyPageProps) {
  const [request, setRequest] = useState<{ command: PlaybackRequest }>({ command: null });
  const [snapshot, setSnapshot] = useState<PlaybackSnapshot>();
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');
  const [readError, setReadError] = useState<string>();
  const [actionError, setActionError] = useState<string>();
  const [progress, setProgress] = useState({ position: 0, sampledAt: 0 });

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
      setProgress({ position: playback.progressMs, sampledAt: performance.now() });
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

  useEffect(() => {
    if (!isPlaying || !snapshot) return;

    const interval = setInterval(() => {
      setProgress(current => ({
        ...current,
        position: Math.min(duration, snapshot.progressMs + performance.now() - current.sampledAt),
      }));
    }, 250);

    return () => clearInterval(interval);
  }, [isPlaying, snapshot, duration]);

  function requestPlayback(command: PlaybackRequest = null, clearError = true) {
    if (clearError) setActionError(undefined);
    setStatus('loading');
    setRequest({ command });
  }

  const controlsDisabled = status !== 'ready';
  const volume = snapshot?.volume ?? null;
  const error = readError ?? actionError;
  useControlRefresh(refreshVersion, status === 'loading', () => requestPlayback(null, false));

  const playback = snapshot && (
    <div className="playback">
      <PlaybackArtwork key={snapshot.track?.artworkUrl} url={snapshot.track?.artworkUrl ?? null}
        spotify={snapshot.isSpotify || snapshot.isReadOnly} />
      <div className="playback__details">
        {snapshot.track ? (
          <>
            <h2>{snapshot.track.spotifyUrl
              ? <a href={snapshot.track.spotifyUrl} target="_blank" rel="noreferrer">{snapshot.track.title}</a>
              : snapshot.track.title}</h2>
            <p>{snapshot.track.artist} · {snapshot.track.album}</p>
            <p>{isPlaying ? 'Playing' : 'Paused'} · {snapshot.device ?? 'No playback device'}</p>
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
            <button type="button" disabled={controlsDisabled}
              onClick={() => requestPlayback({ action: canPause ? 'pause' : 'play' })}>
              {canPause ? 'Pause' : 'Play'}
            </button>
            <button type="button" disabled={controlsDisabled}
              onClick={() => requestPlayback({ action: 'next' })}>Next</button>
          </div>
        )}
        {(snapshot.track || snapshot.isSpotify) && volume !== null && (
          snapshot.isReadOnly || (snapshot.isSpotify && !snapshot.canChangeVolume)
            ? <p>Volume {volume}%</p>
            : <div className="playback__controls" role="group" aria-label="Volume controls">
              <button type="button" aria-label="Lower volume" disabled={controlsDisabled || volume === 0}
                onClick={() => requestPlayback({ volume: Math.max(0, volume - 5) })}>−</button>
              <span>Volume {volume}%</span>
              <button type="button" aria-label="Raise volume" disabled={controlsDisabled || volume === 100}
                onClick={() => requestPlayback({ volume: Math.min(100, volume + 5) })}>+</button>
            </div>
        )}
        {snapshot.isSpotify && (
          <>
            {!snapshot.track && <p>{snapshot.device ?? 'No playback device'}</p>}
            {snapshot.isReadOnly && snapshot.device && <p>Playback controls are unavailable on this device.</p>}
          </>
        )}
      </div>
    </div>
  );

  return (
    <section aria-labelledby="spotify-title">
      <SubviewNavigation
        heading={<h1 id="spotify-title">Spotify</h1>}
        label="Spotify views"
        activeId={subview}
        onSelect={onSelectSubview}
        feedback={<>
          {status === 'loading' && !snapshot && <LoadingState message="Loading playback…" />}
          {error && <ErrorState message={error} onRetry={() => requestPlayback()} />}
        </>}
        views={[
          { id: 'playing', label: 'Playing', content: playback },
          {
            id: 'devices', label: 'Devices', content: snapshot && (
              snapshot.isSpotify
                ? <DeviceChooser disabled={controlsDisabled} onSelect={deviceId => requestPlayback({ deviceId })} />
                : <EmptyState message={deviceSelectionUnavailable} />
            ),
          },
        ]}
      />
    </section>
  );
}
