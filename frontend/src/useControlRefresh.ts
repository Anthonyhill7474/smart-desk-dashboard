import { useEffect, useRef } from 'react';

export function useControlRefresh(revision: number, busy: boolean, refresh: () => void) {
  const lastRefresh = useRef(revision);

  useEffect(() => {
    // Let an in-flight touch action finish before reading the result of hardware input.
    if (busy || lastRefresh.current === revision) return;
    lastRefresh.current = revision;
    refresh();
  }, [revision, busy, refresh]);
}
