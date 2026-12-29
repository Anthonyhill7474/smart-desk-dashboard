import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import type { PlaybackSnapshot } from './api';
import { EmptyState } from './DashboardStates';

const fixtures = new Map([
  ['window-signal', [
    { startMs: 0, words: 'The copper latch is warm' },
    { startMs: 2_000, words: 'One window borrows daylight' },
    { startMs: 7_000, words: 'A paper compass points toward the narrow strip of afternoon beneath the door' },
    { startMs: 14_000, words: 'I count the rafters slowly' },
    { startMs: 22_000, words: 'A pencil rolls across the desk' },
    { startMs: 35_000, words: 'The kettle clicks and settles' },
    { startMs: 50_000, words: 'A crease runs through the map' },
    { startMs: 70_000, words: 'I fold the corners inward' },
    { startMs: 95_000, words: 'The window holds a square of blue' },
    { startMs: 120_000, words: 'The hinge lets go of summer' },
    { startMs: 150_000, words: 'We leave a lamp beside the stairs' },
    { startMs: 170_000, words: 'And close the wooden drawer' },
  ]],
]);

export function getLyricsFixture(snapshot: PlaybackSnapshot | undefined) {
  const track = snapshot?.track;
  if (!track || snapshot?.isSpotify || track.spotifyUrl || !track.lyricsFixtureId) return undefined;
  return fixtures.get(track.lyricsFixtureId);
}

export const lyricsRefreshMs = 5000;
export const lyricsTimingMaxAgeMs = 15000;

type LyricsProps = {
  lines: NonNullable<ReturnType<typeof getLyricsFixture>>;
  position: number;
  playback: ReactNode;
};

export function SpotifyLyrics({ lines, position, playback }: LyricsProps) {
  const [following, setFollowing] = useState(true);
  const list = useRef<HTMLOListElement>(null);
  const current = useRef<HTMLLIElement>(null);
  const followedScrollTop = useRef(0);
  const next = lines.findIndex(line => line.startMs > position);
  const active = (next === -1 ? lines.length : next) - 1;

  useLayoutEffect(() => {
    if (!following || !list.current || !current.current) return;
    const viewport = list.current;
    const line = current.current;
    // Scroll only the list and keep the top of very long lines readable.
    viewport.scrollTop = line.offsetTop - Math.max(0, (viewport.clientHeight - line.offsetHeight) / 2);
    followedScrollTop.current = viewport.scrollTop;
  }, [following, active]);

  return (
    <div className="spotify-lyrics">
      <div className="spotify-lyrics__playback">
        {playback}
        <p>Synthetic lyrics</p>
      </div>
      <div className="spotify-lyrics__reading">
        <ol className="spotify-lyrics__lines" aria-label="Timed lyrics" tabIndex={0} data-subview-scroll ref={list}
          onScroll={event => {
            if (Math.abs(event.currentTarget.scrollTop - followedScrollTop.current) > 1) setFollowing(false);
          }}>
          {lines.map((line, index) => (
            <li key={line.startMs} ref={index === active ? current : undefined}
              aria-current={index === active ? 'true' : undefined}
              className={index < active ? 'spotify-lyrics__past' : undefined}>
              {line.words}
            </li>
          ))}
        </ol>
        <div className="spotify-lyrics__follow">
          <button type="button" aria-disabled={following} onClick={() => setFollowing(true)}>
            {following ? 'Following playback' : 'Return to current line'}
          </button>
        </div>
      </div>
    </div>
  );
}

export function LyricsUnavailable({ timing }: { timing?: 'stale' | 'missing' }) {
  const message = timing === 'stale' ? 'Lyrics timing is stale. Refresh playback to resume.'
    : timing === 'missing' ? 'Lyrics timing is unavailable.'
    : 'Lyrics are unavailable for this track.';
  return <EmptyState message={message} />;
}
