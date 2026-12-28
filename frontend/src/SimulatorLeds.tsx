import { useEffect, useState } from 'react';
import { subscribeSnapshots } from './liveSnapshots';

const ledIds = [1, 2, 3];

type Color = { red: number; green: number; blue: number };
type Led = { led: number; color: Color };
type LedSnapshot = { revision: number; leds: Led[] };

function isColor(value: unknown): value is Color {
  return typeof value === 'object' && value !== null && ['red', 'green', 'blue'].every(channel => {
    const level = (value as Record<string, unknown>)[channel];
    return typeof level === 'number' && Number.isInteger(level) && level >= 0 && level <= 255;
  });
}

function isLedSnapshot(value: unknown): value is LedSnapshot {
  if (typeof value !== 'object' || value === null
    || !('revision' in value) || typeof value.revision !== 'number'
    || !Number.isSafeInteger(value.revision) || value.revision < 0
    || !('leds' in value) || !Array.isArray(value.leds) || value.leds.length !== ledIds.length) {
    return false;
  }

  return value.leds.every((entry: unknown, index) => typeof entry === 'object' && entry !== null
    && 'led' in entry && entry.led === ledIds[index] && 'color' in entry && isColor(entry.color));
}

export function SimulatorLeds({ isHardwareAvailable }: { isHardwareAvailable?: boolean }) {
  const [snapshot, setSnapshot] = useState<LedSnapshot>();
  const [interrupted, setInterrupted] = useState(false);

  useEffect(() => subscribeSnapshots('/api/simulator/leds/updates', 'LedOutput', isLedSnapshot, update => {
    setSnapshot(update);
    setInterrupted(false);
  }, () => setInterrupted(true)), []);

  return (
    <div className="simulator__output" role="group" aria-label="RGB output">
      {isHardwareAvailable === false && <p role="status">Hardware unavailable. Colours show the last applied output.</p>}
      <div className="simulator__leds">
        {ledIds.map((id, index) => {
          const color = snapshot?.leds[index].color;
          const lit = color && (color.red !== 0 || color.green !== 0 || color.blue !== 0);
          const rgb = lit ? `rgb(${color.red}, ${color.green}, ${color.blue})` : undefined;
          const description = color ? rgb ?? 'Off' : 'Waiting for output';
          return (
            <div key={id} className="simulator__led">
              <span aria-hidden="true" className="simulator__swatch" style={{ backgroundColor: rgb }} />
              <span>LED {id}</span>
              <span>{description}</span>
            </div>
          );
        })}
      </div>
      {interrupted && <p role="status">RGB output updates interrupted. Reconnecting…</p>}
    </div>
  );
}
