import { useEffect, useState } from 'react';
import { ApiError, getWeather, type WeatherReading } from './api';

type WeatherState = {
  status: 'loading' | 'available' | 'stale' | 'unavailable' | 'error';
  reading?: WeatherReading;
};

export type WeatherView = WeatherState & { retry: () => void };

export function useWeather(enabled: boolean): WeatherView {
  const [state, setState] = useState<WeatherState>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    let poll: ReturnType<typeof setTimeout>;

    async function read() {
      try {
        const snapshot = await getWeather(AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)]));
        if (controller.signal.aborted) return;
        if (snapshot.status === 'unavailable') {
          setState(current => ({ ...current, status: 'unavailable' }));
        } else {
          setState({ status: snapshot.status, reading: snapshot });
        }
      } catch (error) {
        if (controller.signal.aborted) return;
        const status = error instanceof ApiError && error.kind === 'network' ? 'unavailable' : 'error';
        setState(current => ({ ...current, status }));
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
    ...state,
    retry() {
      setState(current => ({ ...current, status: 'loading' }));
      setAttempt(current => current + 1);
    },
  };
}
