import { useEffect, useState } from 'react';
import { ApiError, getFitness, type FitnessSnapshot } from './api';

type FitnessState = {
  status: 'loading' | 'ready' | 'unavailable' | 'error';
  reading?: { snapshot: FitnessSnapshot; readAt: string };
};

export type FitnessView = FitnessState & { retry: () => void };

export function useFitness(enabled: boolean): FitnessView {
  const [state, setState] = useState<FitnessState>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)]);
    getFitness(signal).then(snapshot => {
      if (!controller.signal.aborted) {
        setState({ status: 'ready', reading: { snapshot, readAt: new Date().toISOString() } });
      }
    }, error => {
      if (controller.signal.aborted) return;
      const status = error instanceof ApiError && error.kind === 'network' ? 'unavailable' : 'error';
      setState(current => ({ ...current, status }));
    });
    return () => controller.abort();
  }, [enabled, attempt]);

  return {
    ...state,
    retry() {
      setState(current => ({ ...current, status: 'loading' }));
      setAttempt(current => current + 1);
    },
  };
}
