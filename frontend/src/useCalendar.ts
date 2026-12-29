import { useEffect, useState } from 'react';
import { ApiError, getCalendar, type CalendarSnapshot } from './api';

type CalendarStatus = 'loading' | 'ready' | 'unavailable' | 'error';
type CalendarReading = {
  status: CalendarStatus;
  lastSuccess?: { snapshot: CalendarSnapshot; readAt: Date };
};

export type CalendarView = CalendarReading & { retry: () => void };

export function useCalendar(enabled: boolean): CalendarView {
  const [reading, setReading] = useState<CalendarReading>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    let poll: ReturnType<typeof setTimeout>;

    async function read() {
      try {
        const snapshot = await getCalendar(AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)]));
        if (controller.signal.aborted) return;
        if (snapshot.status === 'available' || snapshot.status === 'empty') {
          setReading({ status: 'ready', lastSuccess: { snapshot, readAt: new Date() } });
        } else {
          const status = snapshot.status;
          setReading(current => ({ ...current, status }));
        }
      } catch (error) {
        if (controller.signal.aborted) return;
        const status = error instanceof ApiError && error.kind === 'network' ? 'unavailable' : 'error';
        setReading(current => ({ ...current, status }));
      }
      poll = setTimeout(read, 60_000);
    }

    void read();
    return () => {
      controller.abort();
      clearTimeout(poll);
    };
  }, [enabled, attempt]);

  return {
    ...reading,
    retry() {
      setReading(current => ({ ...current, status: 'loading' }));
      setAttempt(current => current + 1);
    },
  };
}
