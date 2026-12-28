import { useEffect, useState } from 'react';

const buttonPath = '/api/simulator/buttons';
const buttonIds = [1, 2, 3, 4, 5];

export function ButtonSimulator() {
  const [enabled, setEnabled] = useState(false);
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);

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

  async function clickButton(button: number) {
    setSending(true);
    setFailed(false);
    try {
      for (const edge of ['Pressed', 'Released']) {
        const response = await fetch(buttonPath, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ button, edge }),
        });
        if (response.status !== 204) {
          throw new Error('Simulated input was rejected.');
        }
      }
    } catch {
      setFailed(true);
    } finally {
      setSending(false);
    }
  }

  if (!enabled) return null;

  return (
    <section className="simulator" aria-labelledby="simulator-title">
      <h2 id="simulator-title">Hardware simulator</h2>
      <div className="simulator__buttons">
        {buttonIds.map(button => (
          <button key={button} type="button" disabled={sending} onClick={() => void clickButton(button)}>
            Button {button}
          </button>
        ))}
      </div>
      {failed && <p role="status">Could not send simulated button input. Try again.</p>}
    </section>
  );
}
