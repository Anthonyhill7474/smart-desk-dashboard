import { useEffect, useRef, useState } from 'react';
import { subscribeSnapshots } from './liveSnapshots';

const ledIds = [1, 2, 3];

type Color = { red: number; green: number; blue: number };
type Led = { led: number; color: Color };
type LedSnapshot = { revision: number; leds: Led[]; overriddenLeds: number[] };
const ledPath = '/api/simulator/leds';
const off = { red: 0, green: 0, blue: 0 };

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
    || !('overriddenLeds' in value) || !Array.isArray(value.overriddenLeds)
    || !value.overriddenLeds.every(id => ledIds.includes(id))
    || !('leds' in value) || !Array.isArray(value.leds) || value.leds.length !== ledIds.length) {
    return false;
  }

  return value.leds.every((entry: unknown, index) => typeof entry === 'object' && entry !== null
    && 'led' in entry && entry.led === ledIds[index] && 'color' in entry && isColor(entry.color));
}

function LedControls({ id, disabled, onSet }: { id: number; disabled: boolean; onSet: (color: Color) => void }) {
  const picker = useRef<HTMLInputElement>(null);
  return (
    <div className="simulator__buttons">
      <input ref={picker} type="color" defaultValue="#ffffff" disabled={disabled} aria-label={`LED ${id} colour`} />
      <button type="button" disabled={disabled} onClick={() => {
        const hex = picker.current?.value;
        if (hex && /^#[0-9a-f]{6}$/i.test(hex)) {
          onSet({
            red: parseInt(hex.slice(1, 3), 16),
            green: parseInt(hex.slice(3, 5), 16),
            blue: parseInt(hex.slice(5, 7), 16),
          });
        }
      }}>Set LED {id}</button>
      <button type="button" disabled={disabled} onClick={() => onSet(off)}>Turn LED {id} off</button>
    </div>
  );
}

export function SimulatorLeds({ isHardwareAvailable }: { isHardwareAvailable?: boolean }) {
  const [snapshot, setSnapshot] = useState<LedSnapshot>();
  const [interrupted, setInterrupted] = useState(false);
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);
  const disabled = sending || !snapshot || interrupted || isHardwareAvailable === false;

  async function send(path: string, method: 'PUT' | 'DELETE', color?: Color) {
    setSending(true);
    setFailed(false);
    try {
      const response = await fetch(path, {
        method,
        ...(color && { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(color) }),
      });
      if (response.status !== 204) setFailed(true);
    } catch {
      setFailed(true);
    } finally {
      setSending(false);
    }
  }

  useEffect(() => subscribeSnapshots('/api/simulator/leds/updates', 'LedOutput', isLedSnapshot, update => {
    setSnapshot(update);
    setInterrupted(false);
  }, () => setInterrupted(true)), []);

  return (
    <div className="simulator__output" role="group" aria-label="RGB output">
      {isHardwareAvailable === false && <p role="status">Hardware unavailable. Colours show the last applied output.</p>}
      <p>LED 3 shows focus timer status during a session. Manual overrides hold their colour until you restore application lighting.</p>
      <div className="simulator__leds">
        {ledIds.map((id, index) => {
          const color = snapshot?.leds[index].color;
          const lit = color && (color.red !== 0 || color.green !== 0 || color.blue !== 0);
          const rgb = lit ? `rgb(${color.red}, ${color.green}, ${color.blue})` : undefined;
          const description = color ? rgb ?? 'Off' : 'Waiting for output';
          return (
            <div key={id} className="simulator__led">
              <div className="simulator__led-state">
                <span aria-hidden="true" className="simulator__swatch" style={{ backgroundColor: rgb }} />
                <span>LED {id}{snapshot?.overriddenLeds.includes(id) && ' · Override'}</span>
                <span>{description}</span>
              </div>
              <LedControls id={id} disabled={disabled} onSet={color => void send(`${ledPath}/${id}`, 'PUT', color)} />
            </div>
          );
        })}
      </div>
      <div className="simulator__buttons simulator__led-actions">
        <button type="button" disabled={disabled} onClick={() => void send(`${ledPath}/all-off`, 'PUT')}>
          Turn all LEDs off
        </button>
        <button type="button" disabled={disabled || !snapshot?.overriddenLeds.length}
          onClick={() => void send(`${ledPath}/overrides`, 'DELETE')}>
          Restore application lighting
        </button>
      </div>
      {failed && <p role="status">Could not apply the RGB command. Check the output and try again.</p>}
      {interrupted && <p role="status">RGB output updates interrupted. Reconnecting…</p>}
    </div>
  );
}
