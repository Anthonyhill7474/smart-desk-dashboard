import { useEffect, useState } from 'react';
import { getIntegrationStatus, type IntegrationStatusSnapshot } from './api';

export type IntegrationStatus = IntegrationStatusSnapshot | 'pending' | 'unavailable';

export function useIntegrationStatus() {
  const [status, setStatus] = useState<IntegrationStatus>('pending');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let timer: ReturnType<typeof setTimeout>;

    async function refresh() {
      try {
        const result = await getIntegrationStatus(signal);
        if (!signal.aborted) setStatus(result);
      } catch {
        if (!signal.aborted) setStatus('unavailable');
      }
      if (!signal.aborted) timer = setTimeout(refresh, 3000);
    }

    void refresh();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [attempt]);

  return {
    status,
    refresh: () => {
      setStatus('pending');
      setAttempt(current => current + 1);
    },
  };
}
