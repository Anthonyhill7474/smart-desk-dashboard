import { useEffect, useState } from 'react';
import { getNavigation, selectPage, type NavigationSnapshot } from './api';
import { DashboardShell } from './DashboardShell';
import { ErrorState, LoadingState } from './DashboardStates';
import { HomePage } from './HomePage';

export function App() {
  const [navigation, setNavigation] = useState<NavigationSnapshot>();
  const [request, setRequest] = useState<{ pageId?: string }>({});
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');

  useEffect(() => {
    const controller = new AbortController();
    const result = request.pageId === undefined
      ? getNavigation(controller.signal)
      : selectPage(request.pageId, controller.signal);

    result.then(snapshot => {
      if (!controller.signal.aborted) {
        setNavigation(snapshot);
        setStatus('ready');
      }
    }, () => {
      if (!controller.signal.aborted) {
        setStatus('unavailable');
      }
    });

    return () => controller.abort();
  }, [request]);

  function requestNavigation(pageId?: string) {
    setStatus('loading');
    setRequest({ pageId });
  }

  const activePage = navigation?.pages.find(page => page.id === navigation.activePageId);

  return (
    <DashboardShell
      pages={navigation?.pages ?? []}
      activePageId={activePage?.id}
      navigationPending={status === 'loading'}
      onSelectPage={requestNavigation}
    >
      {status === 'loading' && !activePage && <LoadingState message="Loading dashboard pages…" />}
      {status === 'unavailable' && (
        <ErrorState message="Dashboard navigation unavailable." onRetry={() => requestNavigation()} />
      )}
      {activePage?.id === 'home' ? <HomePage /> : activePage && <h1>{activePage.label}</h1>}
    </DashboardShell>
  );
}
