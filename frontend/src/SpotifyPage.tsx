import { useEffect, useState } from 'react';
import { getPlayback, sendPlaybackAction, setPlaybackVolume, type PlaybackAction, type PlaybackSnapshot } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { useControlRefresh } from './useControlRefresh';

type PlaybackRequest = { action?: PlaybackAction; volume?: number };

function formatPosition(milliseconds: number) {
  const seconds = Math.floor(milliseconds / 1000);
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

function PlaybackArtwork({ url }: { url: string | null }) {
  const [failed, setFailed] = useState(false);

  return (
    <div className="playback__artwork">
      {url && !failed
        ? <img src={url} alt="Album artwork" onError={() => setFailed(true)} />
        : <span>Artwork unavailable</span>}
    </div>
  );
}

export function SpotifyPage({ refreshVersion = 0 }: { refreshVersion?: number }) {
  const [request, setRequest] = useState<PlaybackRequest>({});
  const [snapshot, setSnapshot] = useState<PlaybackSnapshot>();
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');
  const [progress, setProgress] = useState({ position: 0, sampledAt: 0 });

  useEffect(() => {
    const controller = new AbortController();
    const result = request.action
      ? sendPlaybackAction(request.action, controller.signal)
      : request.volume !== undefined
        ? setPlaybackVolume(request.volume, controller.signal)
        : getPlayback(controller.signal);

    result.then(playback => {
      if (!controller.signal.aborted) {
        setSnapshot(playback);
        setProgress({ position: playback.progressMs, sampledAt: performance.now() });
        setStatus('ready');
      }
    }, () => {
      if (!controller.signal.aborted) {
        setStatus('unavailable');
      }
    });

    return () => controller.abort();
  }, [request]);

  const duration = snapshot?.track?.durationMs ?? 0;
  const isPlaying = Boolean(snapshot?.isPlaying && progress.position < duration);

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

  function requestPlayback(next: PlaybackRequest) {
    setStatus('loading');
    setRequest(next);
  }

  const controlsDisabled = status !== 'ready';
  useControlRefresh(refreshVersion, status === 'loading', () => requestPlayback({}));

  return (
    <section aria-labelledby="spotify-title">
      <h1 id="spotify-title">Spotify</h1>
      {status === 'loading' && !snapshot && <LoadingState message="Loading playback…" />}
      {status === 'unavailable' && (
        <ErrorState message="Playback unavailable." onRetry={() => requestPlayback({})} />
      )}
      {snapshot && (
        <div className="playback">
          <PlaybackArtwork key={snapshot.track?.artworkUrl} url={snapshot.track?.artworkUrl ?? null} />
          <div className="playback__details">
            {snapshot.track ? (
              <>
                <h2>{snapshot.track.title}</h2>
                <p>{snapshot.track.artist} · {snapshot.track.album}</p>
                <p>{isPlaying ? 'Playing' : 'Paused'} · {snapshot.device ?? 'No playback device'}</p>
                <progress aria-label="Playback progress" value={progress.position} max={duration} />
                <div className="playback__times">
                  <span>{formatPosition(progress.position)}</span>
                  <span>{formatPosition(duration)}</span>
                </div>
                <div className="playback__controls" role="group" aria-label="Playback controls">
                  <button type="button" disabled={controlsDisabled}
                    onClick={() => requestPlayback({ action: 'previous' })}>Previous</button>
                  <button type="button" disabled={controlsDisabled}
                    onClick={() => requestPlayback({ action: isPlaying ? 'pause' : 'play' })}>
                    {isPlaying ? 'Pause' : 'Play'}
                  </button>
                  <button type="button" disabled={controlsDisabled}
                    onClick={() => requestPlayback({ action: 'next' })}>Next</button>
                </div>
                <div className="playback__controls" role="group" aria-label="Volume controls">
                  <button type="button" aria-label="Lower volume" disabled={controlsDisabled || snapshot.volume === 0}
                    onClick={() => requestPlayback({ volume: Math.max(0, snapshot.volume - 5) })}>−</button>
                  <span>Volume {snapshot.volume}%</span>
                  <button type="button" aria-label="Raise volume" disabled={controlsDisabled || snapshot.volume === 100}
                    onClick={() => requestPlayback({ volume: Math.min(100, snapshot.volume + 5) })}>+</button>
                </div>
              </>
            ) : <EmptyState message="No track is playing." />}
          </div>
        </div>
      )}
    </section>
  );
}
