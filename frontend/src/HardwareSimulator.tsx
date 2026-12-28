import { useEffect, useState } from 'react';
import { SimulatorLeds } from './SimulatorLeds';

const buttonPath = '/api/simulator/buttons';
const encoderPath = '/api/simulator/encoder';
const buttonIds = [1, 2, 3, 4, 5];
const encoderControls = [
  { action: 'Clockwise', label: 'Rotate clockwise' },
  { action: 'CounterClockwise', label: 'Rotate counter-clockwise' },
  { action: 'Click', label: 'Press encoder' },
];

export function HardwareSimulator() {
  const [enabled, setEnabled] = useState(false);
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState<'button' | 'encoder'>();

  useEffect(() => {
    const controller = new AbortController();
    fetch(buttonPath, { signal: controller.signal }).then(response => {
      if (!controller.signal.aborted && response.status === 204) {
        setEnabled(true);
      }
    }, () => {
      // Keep the panel hidden until a simulator is confirmed by the backend.
    });
    return () => controller.abort();
  }, []);

  async function sendInput(path: string, inputs: object[], kind: 'button' | 'encoder') {
    setSending(true);
    setFailed(undefined);
    try {
      for (const input of inputs) {
        const response = await fetch(path, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(input),
        });
        if (response.status !== 204) {
          throw new Error('Simulated input was rejected.');
        }
      }
    } catch {
      setFailed(kind);
    } finally {
      setSending(false);
    }
  }

  function clickButton(button: number) {
    const edges = ['Pressed', 'Released'].map(edge => ({ button, edge }));
    return sendInput(buttonPath, edges, 'button');
  }

  if (!enabled) return null;

  return (
    <section className="simulator" aria-labelledby="simulator-title">
      <h2 id="simulator-title">Hardware simulator</h2>
      <div className="simulator__buttons" role="group" aria-label="Pushbuttons">
        {buttonIds.map(button => (
          <button key={button} type="button" disabled={sending} onClick={() => void clickButton(button)}>
            Button {button}
          </button>
        ))}
      </div>
      <div className="simulator__buttons" role="group" aria-label="Rotary encoder">
        {encoderControls.map(({ action, label }) => (
          <button
            key={action}
            type="button"
            disabled={sending}
            onClick={() => void sendInput(encoderPath, [{ action }], 'encoder')}
          >
            {label}
          </button>
        ))}
      </div>
      {failed && <p role="status">Could not send simulated {failed} input. Try again.</p>}
      <SimulatorLeds />
    </section>
  );
}
