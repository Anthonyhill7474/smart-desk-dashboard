import { useEffect, useState } from 'react';
import {
  getFocusTimer, isFocusDuration, maxFocusDurationSeconds, sendFocusTimerAction, setFocusTimerDuration,
  type FocusTimerAction, type FocusTimerSnapshot,
} from './api';
import { ErrorState, LoadingState } from './DashboardStates';
import { CalendarSummary } from './CalendarPage';
import { DailyPriorities, PrioritySummary } from './DailyPriorities';
import { LocalTasks } from './LocalTasks';
import { SubviewNavigation } from './SubviewNavigation';
import type { CalendarView } from './useCalendar';
import { useControlRefresh } from './useControlRefresh';

type TimerRequest = { action?: FocusTimerAction; durationSeconds?: number };

const statusMessage = {
  Idle: 'Ready',
  Running: 'Focusing',
  Paused: 'Paused',
  Completed: 'Focus session complete',
};

const primaryControl = {
  Idle: { action: 'start', label: 'Start' },
  Running: { action: 'pause', label: 'Pause' },
  Paused: { action: 'resume', label: 'Resume' },
  Completed: { action: 'start', label: 'Start' },
} as const;

function formatRemaining(milliseconds: number) {
  const seconds = Math.ceil(milliseconds / 1000);
  const minutes = Math.floor(seconds / 60);
  const remainder = String(seconds % 60).padStart(2, '0');
  if (minutes < 60) return `${minutes}:${remainder}`;
  return `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, '0')}:${remainder}`;
}

export function FocusSummary({ refreshVersion }: { refreshVersion: number }) {
  const [timer, setTimer] = useState<FocusTimerSnapshot | 'unavailable'>();

  useEffect(() => {
    const controller = new AbortController();
    let refresh: ReturnType<typeof setTimeout> | undefined;

    async function readTimer() {
      try {
        const snapshot = await getFocusTimer(controller.signal);
        if (controller.signal.aborted) return;
        setTimer(snapshot);
        if (snapshot.status === 'Running') refresh = setTimeout(readTimer, 1000);
      } catch {
        if (!controller.signal.aborted) setTimer('unavailable');
      }
    }

    void readTimer();
    return () => {
      controller.abort();
      clearTimeout(refresh);
    };
  }, [refreshVersion]);

  if (!timer) return <LoadingState message="Loading focus timer…" />;
  if (timer === 'unavailable') return <ErrorState message="Focus timer unavailable." />;

  return (
    <p className="home__focus">
      Focus <strong>{formatRemaining(timer.remainingMs)}</strong> · {statusMessage[timer.status]}
    </p>
  );
}

export type ProductivitySubview = 'focus' | 'tasks' | 'priorities';

const productivityHeading = { focus: 'Focus', tasks: 'Tasks', priorities: 'Daily priorities' };

export function ProductivityPage({
  refreshVersion = 0, subview, onSelectSubview, calendar,
}: {
  refreshVersion?: number;
  subview: ProductivitySubview;
  onSelectSubview: (view: ProductivitySubview) => void;
  calendar?: CalendarView;
}) {
  const [draft, setDraft] = useState('');
  return (
    <section className="productivity" aria-label="Productivity">
      <SubviewNavigation
        heading={<h1>{productivityHeading[subview]}</h1>}
        label="Productivity views" activeId={subview} onSelect={onSelectSubview}
        views={[
          { id: 'focus', label: 'Focus', content: (
            <div className="productivity__focus">
              <FocusTimer refreshVersion={refreshVersion} />
              <div className="dashboard-panel productivity__summaries">
                <PrioritySummary showTasks />
                {calendar && <CalendarSummary calendar={calendar} />}
              </div>
            </div>
          ) },
          { id: 'tasks', label: 'Tasks', content: <LocalTasks title={draft} onTitleChange={setDraft} /> },
          { id: 'priorities', label: 'Priorities', content: <DailyPriorities /> },
        ]}
      />
    </section>
  );
}

function FocusTimer({ refreshVersion }: { refreshVersion: number }) {
  const [request, setRequest] = useState<TimerRequest>({});
  const [snapshot, setSnapshot] = useState<FocusTimerSnapshot>();
  const [duration, setDuration] = useState('');
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let refresh: ReturnType<typeof setTimeout> | undefined;

    async function updateTimer(command: TimerRequest = {}) {
      try {
        const timer = command.action
          ? await sendFocusTimerAction(command.action, signal)
          : command.durationSeconds !== undefined
            ? await setFocusTimerDuration(command.durationSeconds, signal)
            : await getFocusTimer(signal);
        if (signal.aborted) return;

        setSnapshot(timer);
        setDuration(String(timer.durationSeconds));
        setStatus('ready');
        // The backend owns elapsed time. Read again only while running on this page.
        if (timer.status === 'Running') refresh = setTimeout(updateTimer, 1000);
      } catch {
        if (!signal.aborted) setStatus('unavailable');
      }
    }

    void updateTimer(request);
    return () => {
      controller.abort();
      clearTimeout(refresh);
    };
  }, [request]);

  function requestTimer(command: TimerRequest) {
    setStatus('loading');
    setRequest(command);
  }

  const seconds = Number(duration);
  const stepBase = isFocusDuration(seconds) ? seconds : snapshot?.durationSeconds ?? 1;
  const controlsDisabled = status !== 'ready';
  useControlRefresh(refreshVersion, status === 'loading', () => requestTimer({}));
  const durationDisabled = controlsDisabled || snapshot?.status === 'Running' || snapshot?.status === 'Paused';
  const canApplyDuration = !durationDisabled && isFocusDuration(seconds) && seconds !== snapshot?.durationSeconds;

  return (
    <section className="dashboard-panel focus-timer" aria-labelledby="focus-timer-title">
      <h2 id="focus-timer-title">Focus timer</h2>
      {status === 'loading' && !snapshot && <LoadingState message="Loading focus timer…" />}
      {status === 'unavailable' && (
        <ErrorState message="Focus timer unavailable." onRetry={() => requestTimer({})} />
      )}
      {snapshot && (
        <>
          <p className="focus-timer__remaining" role="timer" aria-label="Time remaining"
            data-long-time={snapshot.remainingMs >= 100 * 60 * 60 * 1000 || undefined}>
            {formatRemaining(snapshot.remainingMs)}
          </p>
          <p className="focus-timer__status" role="status" data-status={snapshot.status}>
            {statusMessage[snapshot.status]}
          </p>
          <div className="focus-timer__controls" role="group" aria-label="Session controls">
            <button className="button--primary focus-timer__primary" type="button" disabled={controlsDisabled}
              onClick={() => requestTimer({ action: primaryControl[snapshot.status].action })}>
              {primaryControl[snapshot.status].label}
            </button>
            <button type="button" disabled={controlsDisabled || snapshot.status === 'Idle'}
              onClick={() => requestTimer({ action: 'reset' })}>Reset</button>
          </div>
          <form className="focus-timer__duration" onSubmit={event => {
            event.preventDefault();
            if (canApplyDuration) requestTimer({ durationSeconds: seconds });
          }}>
            <label htmlFor="focus-duration">Duration (seconds)</label>
            <fieldset className="focus-timer__controls" aria-label="Duration controls"
              disabled={durationDisabled}>
              <button type="button" aria-label="Subtract one minute" disabled={stepBase <= 1}
                onClick={() => setDuration(String(Math.max(1, stepBase - 60)))}>
                −1 min
              </button>
              <input id="focus-duration" type="number" inputMode="numeric" required min={1}
                max={maxFocusDurationSeconds} step={1} value={duration}
                onInput={event => setDuration(event.currentTarget.value)} />
              <button type="button" aria-label="Add one minute" disabled={stepBase >= maxFocusDurationSeconds}
                onClick={() => setDuration(String(Math.min(maxFocusDurationSeconds, stepBase + 60)))}>
                +1 min
              </button>
              <button type="submit" disabled={!canApplyDuration}>Set duration</button>
            </fieldset>
          </form>
        </>
      )}
    </section>
  );
}
