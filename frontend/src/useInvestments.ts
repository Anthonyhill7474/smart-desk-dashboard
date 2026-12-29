import { useEffect, useState } from 'react';
import { ApiError, getInvestments, type InvestmentSnapshot } from './api';

type InvestmentState = {
  status: 'loading' | 'ready' | 'unavailable' | 'error';
  snapshot?: InvestmentSnapshot;
};

export type InvestmentView = InvestmentState & { retry: () => void };

export function useInvestments(enabled: boolean): InvestmentView {
  const [state, setState] = useState<InvestmentState>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)]);
    getInvestments(signal).then(snapshot => {
      if (!controller.signal.aborted) setState({ status: 'ready', snapshot });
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
