import { useEffect, useState } from 'react';
import { subscribeSnapshots } from './liveSnapshots';

type History = { revision: number; events: unknown[] };
const encoderLabels = {
  Clockwise: 'Encoder clockwise',
  CounterClockwise: 'Encoder counter-clockwise',
  Press: 'Press encoder',
};
type EncoderControl = keyof typeof encoderLabels;
type Mapping = ({ button: number } | { encoder: EncoderControl }) & { action: string };

function isHistory(value: unknown): value is History {
  return typeof value === 'object' && value !== null
    && 'revision' in value && typeof value.revision === 'number'
    && Number.isSafeInteger(value.revision) && value.revision >= 0
    && 'events' in value && Array.isArray(value.events);
}

function isMapping(value: unknown): value is Mapping {
  return typeof value === 'object' && value !== null
    && (('button' in value && typeof value.button === 'number')
      || ('encoder' in value && typeof value.encoder === 'string' && Object.hasOwn(encoderLabels, value.encoder)))
    && 'action' in value && typeof value.action === 'string';
}

function describeEvent(value: unknown): string | undefined {
  if (typeof value !== 'object' || value === null || !('kind' in value)) return;

  switch (value.kind) {
    case 'button':
      if ('button' in value && typeof value.button === 'number' &&
          'edge' in value && typeof value.edge === 'string') {
        return `Button ${value.button} · ${value.edge}`;
      }
      break;
    case 'encoderButton':
      if ('edge' in value && typeof value.edge === 'string') return `Encoder · ${value.edge}`;
      break;
    case 'encoderRotation':
      if ('direction' in value && typeof value.direction === 'string') {
        return value.direction === 'Clockwise' ? 'Encoder · Clockwise' : 'Encoder · Counter-clockwise';
      }
      break;
    case 'availability':
      if ('isAvailable' in value && typeof value.isAvailable === 'boolean') {
        return value.isAvailable ? 'Hardware connected' : 'Hardware disconnected';
      }
      break;
  }
}

export function SimulatorDiagnostics({ activePage }: { activePage?: string }) {
  const [events, setEvents] = useState<string[]>();
  const [interrupted, setInterrupted] = useState(false);
  const [mappings, setMappings] = useState<Mapping[] | null>();
  const [mappingAttempt, setMappingAttempt] = useState(0);

  useEffect(() => subscribeSnapshots('/api/diagnostics/hardware-events', 'HardwareHistory', isHistory, snapshot => {
    setEvents(snapshot.events.map(describeEvent).filter(event => event !== undefined).reverse());
    setInterrupted(false);
  }, () => setInterrupted(true)), []);

  useEffect(() => {
    const controller = new AbortController();
    setMappings(undefined);
    async function loadMappings() {
      try {
        const response = await fetch('/api/diagnostics/control-mappings', { signal: controller.signal });
        if (!response.ok) throw new Error('Control mappings unavailable.');
        const body: unknown = await response.json();
        if (!Array.isArray(body) || !body.every(isMapping)) throw new Error('Invalid control mappings.');
        if (!controller.signal.aborted) setMappings(body);
      } catch {
        if (!controller.signal.aborted) setMappings(null);
      }
    }
    void loadMappings();
    return () => controller.abort();
  }, [activePage, mappingAttempt]);

  return (
    <div className="simulator__diagnostics">
      <h3>Control mappings</h3>
      <p>Active page · {activePage ?? 'Loading…'}</p>
      {mappings === undefined && <p>Loading control mappings…</p>}
      {mappings === null && (
        <p>Control mappings unavailable. <button type="button" onClick={() => {
          setMappings(undefined);
          setMappingAttempt(attempt => attempt + 1);
        }}>Retry</button></p>
      )}
      {mappings && (
        <ul aria-label="Effective control mappings">
          {mappings.map(mapping => {
            const control = 'button' in mapping ? `Button ${mapping.button}` : encoderLabels[mapping.encoder];
            return <li key={control}>{control} · {mapping.action}</li>;
          })}
        </ul>
      )}
      <h3>Recent hardware events</h3>
      {interrupted && <p role="status">Hardware event updates interrupted. Reconnecting…</p>}
      {events === undefined && !interrupted && <p>Waiting for event history…</p>}
      {events?.length === 0 && <p>No recent events.</p>}
      {!!events?.length && (
        <ol className="simulator__history" aria-label="Recent hardware events" tabIndex={0}>
          {events.map((event, index) => <li key={index}>{event}</li>)}
        </ol>
      )}
    </div>
  );
}
