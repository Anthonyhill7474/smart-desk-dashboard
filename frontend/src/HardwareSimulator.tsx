import { useEffect, useState } from 'react';
import { SimulatorDiagnostics } from './SimulatorDiagnostics';
import { SimulatorLeds } from './SimulatorLeds';

const buttonPath = '/api/simulator/buttons';
const encoderPath = '/api/simulator/encoder';
const buttonIds = [1, 2, 3, 4, 5];
const encoderControls = [
  { action: 'Clockwise', label: 'Rotate clockwise' },
  { action: 'CounterClockwise', label: 'Rotate counter-clockwise' },
  { action: 'Click', label: 'Press encoder' },
];

type Props = {
  activePage?: string;
  isHardwareAvailable?: boolean;
};

export function HardwareSimulator({ activePage, isHardwareAvailable }: Props) {
  const [enabled, setEnabled] = useState(false);
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState<'button' | 'encoder' | 'availability'>();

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

  async function sendInput(path: string, inputs: object[], kind: 'button' | 'encoder' | 'availability') {
    setSending(true);
    setFailed(undefined);
    try {
      for (const input of inputs) {
        const response = await fetch(path, {
          method: kind === 'availability' ? 'PUT' : 'POST',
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
      <div className="simulator__buttons">
        <button
          type="button"
          disabled={sending || isHardwareAvailable === undefined}
          onClick={() => void sendInput('/api/simulator/availability', [{ isAvailable: !isHardwareAvailable }], 'availability')}
        >
          {isHardwareAvailable === undefined ? 'Waiting for hardware status'
            : isHardwareAvailable ? 'Disconnect simulated hardware' : 'Reconnect simulated hardware'}
        </button>
      </div>
      {failed && <p role="status">{failed === 'availability'
        ? 'Could not change simulated hardware availability. Try again.'
        : `Could not send simulated ${failed} input. Try again.`}</p>}
      <SimulatorLeds isHardwareAvailable={isHardwareAvailable} />
      <SimulatorDiagnostics activePage={activePage} />
    </section>
  );
}
