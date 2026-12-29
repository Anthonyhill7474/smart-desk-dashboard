import { useEffect, useState } from 'react';
import { getDailyPriorities, isTaskStorageCorrupted, updateDailyPriority, type DailyPrioritiesSnapshot } from './api';
import { EmptyState, ErrorState, LoadingState } from './DashboardStates';
import { taskStorageError } from './LocalTasks';

type Reading = { snapshot: DailyPrioritiesSnapshot; expiresAt: number; readAt: Date };
type Status = 'loading' | 'ready' | 'saving' | 'unavailable';

function read(snapshot: DailyPrioritiesSnapshot): Reading {
  return { snapshot, expiresAt: performance.now() + snapshot.refreshAfterMs, readAt: new Date() };
}

function useDailyPriorities() {
  const [reading, setReading] = useState<Reading>();
  const [status, setStatus] = useState<Status>('loading');
  const [attempt, setAttempt] = useState(0);
  const [error, setError] = useState<string>();

  function reload() {
    setStatus('loading');
    setError(undefined);
    setAttempt(current => current + 1);
  }

  function reportFailure(reason: unknown, message: string) {
    if (isTaskStorageCorrupted(reason)) {
      setReading(undefined);
      setError(taskStorageError);
    } else {
      setError(message);
    }
    setStatus('unavailable');
  }

  useEffect(() => {
    const controller = new AbortController();
    getDailyPriorities(controller.signal).then(snapshot => {
      if (controller.signal.aborted) return;
      setReading(read(snapshot));
      setStatus('ready');
    }, reason => {
      if (!controller.signal.aborted) reportFailure(reason, 'Daily priorities are unavailable.');
    });
    return () => controller.abort();
  }, [attempt]);

  useEffect(() => {
    if (status !== 'ready' || !reading) return;
    const refresh = setTimeout(reload, Math.max(0, reading.expiresAt - performance.now()));
    return () => clearTimeout(refresh);
  }, [status, reading]);

  const snapshot = reading?.snapshot;
  async function change(id: string, assigned: boolean) {
    if (!snapshot || status !== 'ready') return false;
    setStatus('saving');
    try {
      setReading(read(await updateDailyPriority(snapshot.date, id, assigned)));
      setStatus('ready');
      return true;
    } catch (reason) {
      reportFailure(reason, 'Could not update daily priorities. Reload the list to check its current state.');
      return false;
    }
  }

  return { reading, status, error, reload, change };
}

export function PrioritySummary({ showTasks = false }: { showTasks?: boolean }) {
  const { reading, status, error, reload } = useDailyPriorities();
  const priorities = reading?.snapshot.priorities ?? [];
  const completed = priorities.filter(task => task.isCompleted).length;
  return (
    <section className="priority-summary" aria-label="Today’s priorities">
      <h2>Today’s priorities</h2>
      {status === 'loading' && <LoadingState message="Loading daily priorities…" />}
      {error && <ErrorState message={error} onRetry={reload} />}
      {reading && status !== 'ready' && (
        <p role="status">Last loaded for {reading.snapshot.date} at{' '}
          <time dateTime={reading.readAt.toISOString()}>
            {reading.readAt.toLocaleTimeString(undefined, { timeStyle: 'short', timeZone: 'Australia/Melbourne' })}
          </time> Melbourne time.
        </p>
      )}
      {reading && (priorities.length > 0 ? (
        <>
          {showTasks && (
            <ul className="priority-summary__list" aria-label="Priority tasks" role="list" tabIndex={0} data-subview-scroll>
              {priorities.map(task => (
                <li key={task.id}>
                  <strong>{task.title}</strong>
                  <span>{task.isCompleted ? 'Completed' : 'Open'}</span>
                </li>
              ))}
            </ul>
          )}
          <p>{completed} of {priorities.length} complete · {priorities.length - completed} open</p>
          {showTasks && <progress className="productivity__progress" aria-label="Today’s priority completion"
            value={completed} max={priorities.length} />}
        </>
      ) : <EmptyState message={status === 'ready' ? 'No priorities today.' : 'The last loaded list was empty.'} />)}
    </section>
  );
}

export function DailyPriorities() {
  const { reading, status, error, reload, change } = useDailyPriorities();
  const [selected, setSelected] = useState('');
  const snapshot = reading?.snapshot;
  const taskId = snapshot?.availableTasks.some(task => task.id === selected) ? selected : '';

  async function update(id: string, assigned: boolean) {
    if (await change(id, assigned)) setSelected('');
  }

  return (
    <div className="daily-priorities">
      {status === 'loading' && <LoadingState message="Loading daily priorities…" />}
      {status === 'saving' && <LoadingState message="Saving daily priorities…" />}
      {error && <ErrorState message={error} onRetry={reload} />}
      {snapshot && (
        <>
          {(status === 'unavailable' || status === 'loading') && (
            <p role="status">Showing the last loaded list for <time dateTime={snapshot.date}>{snapshot.date}</time>.</p>
          )}
          <form className="daily-priorities__form" onSubmit={event => {
            event.preventDefault();
            if (taskId) void update(taskId, true);
          }}>
            <label htmlFor="priority-task">Task to prioritise</label>
            <select id="priority-task" value={taskId}
              disabled={status !== 'ready' || snapshot.availableTasks.length === 0}
              onChange={event => setSelected(event.currentTarget.value)}>
              <option value="">{snapshot.availableTasks.length ? 'Choose an open task' : 'No open tasks to add'}</option>
              {snapshot.availableTasks.map(task => <option key={task.id} value={task.id}>{task.title}</option>)}
            </select>
            <button className="button--primary" type="submit" disabled={!taskId || status !== 'ready'}>Add priority</button>
          </form>
          {snapshot.priorities.length === 0 ? (
            <EmptyState message={status === 'unavailable' || status === 'loading'
              ? 'The last loaded list was empty.'
              : 'No priorities today.'} />
          ) : (
            <ul role="list" aria-label="Daily priorities" className="daily-priorities__cards" tabIndex={0} data-subview-scroll>
              {snapshot.priorities.map(task => (
                <li key={task.id} className="dashboard-panel daily-priorities__card">
                  <h2>{task.title}</h2>
                  <p>{task.isCompleted ? 'Completed' : 'Open'}</p>
                  <button type="button" disabled={status !== 'ready'} aria-label={`Remove priority for ${task.title}`}
                    onClick={() => void update(task.id, false)}>Remove priority</button>
                </li>
              ))}
            </ul>
          )}
        </>
      )}
    </div>
  );
}
