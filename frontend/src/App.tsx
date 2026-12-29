import { useEffect, useRef, useState } from 'react';
import { getNavigation, selectPage, type DashboardPage } from './api';
import { AppearanceSettings } from './AppearanceSettings';
import { CalendarPage, type CalendarSubview } from './CalendarPage';
import { DashboardShell } from './DashboardShell';
import { ErrorState, LoadingState } from './DashboardStates';
import { FitnessPage, type FitnessSubview } from './FitnessPage';
import { useFitness } from './useFitness';
import { HomePage } from './HomePage';
import { InvestmentsPage, type InvestmentSubview } from './InvestmentsPage';
import { useInvestments } from './useInvestments';
import { subscribeDashboardUpdates } from './dashboardUpdates';
import { HardwareSimulator } from './HardwareSimulator';
import { SpotifyPage, type SpotifySubview } from './SpotifyPage';
import { ProductivityPage, type ProductivitySubview } from './ProductivityPage';
import { DeviceSettingsPage } from './DeviceSettingsPage';
import { SubviewNavigation } from './SubviewNavigation';
import { useDashboardPalette } from './useDashboardPalette';
import { useCalendar } from './useCalendar';
import { useWeather } from './useWeather';
import { WeatherPage, type WeatherSubview } from './WeatherPage';

type DashboardView = {
  connection: 'connecting' | 'connected' | 'interrupted';
  activePageId?: string;
  isHardwareAvailable?: boolean;
  controlRevision?: number;
  playbackRevision?: number;
  calendarScrollSteps?: number;
  refreshVersion?: number;
  playbackRefreshVersion?: number;
};

export function App() {
  const appearance = useDashboardPalette();
  const [pages, setPages] = useState<DashboardPage[]>([]);
  const [spotifySubview, setSpotifySubview] = useState<SpotifySubview>('playing');
  const [calendarSubview, setCalendarSubview] = useState<CalendarSubview>('day');
  const [calendarDate, setCalendarDate] = useState<string>();
  const [weatherSubview, setWeatherSubview] = useState<WeatherSubview>('today');
  const [productivitySubview, setProductivitySubview] = useState<ProductivitySubview>('focus');
  const [fitnessSubview, setFitnessSubview] = useState<FitnessSubview>('overview');
  const [investmentSubview, setInvestmentSubview] = useState<InvestmentSubview>('watchlist');
  const [investmentSymbol, setInvestmentSymbol] = useState<string>();
  const [settingsSubview, setSettingsSubview] = useState<'services' | 'display'>('services');
  const [dashboard, setDashboard] = useState<DashboardView>({ connection: 'connecting' });
  const pushCount = useRef(0);
  const [request, setRequest] = useState<{ pageId?: string }>({});
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');

  useEffect(() => {
    let previousWeatherRevision: number | undefined;
    return subscribeDashboardUpdates(snapshot => {
      const weatherRequest = snapshot.weatherSectionRequest;
      if (weatherRequest && snapshot.activePageId === 'weather' && previousWeatherRevision !== undefined
        && weatherRequest.revision > previousWeatherRevision) {
        setWeatherSubview(weatherRequest.section);
      }
      previousWeatherRevision = weatherRequest?.revision ?? 0;
      const received = ++pushCount.current;
      setDashboard(current => ({
        connection: 'connected',
        activePageId: snapshot.activePageId,
        isHardwareAvailable: snapshot.isHardwareAvailable,
        controlRevision: snapshot.controlRevision,
        playbackRevision: snapshot.playbackRevision,
        calendarScrollSteps: snapshot.calendarScrollSteps,
        refreshVersion: current.connection === 'connected' && current.controlRevision === snapshot.controlRevision
          ? current.refreshVersion : received,
        playbackRefreshVersion: current.connection === 'connected' && current.controlRevision === snapshot.controlRevision
          && current.playbackRevision === snapshot.playbackRevision ? current.playbackRefreshVersion : received,
      }));
    }, () => {
      previousWeatherRevision = undefined;
      setDashboard(current => ({ ...current, connection: 'interrupted' }));
    });
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const pushesAtRequestStart = pushCount.current;
    const result = request.pageId === undefined
      ? getNavigation(controller.signal)
      : selectPage(request.pageId, controller.signal);

    result.then(snapshot => {
      if (!controller.signal.aborted) {
        setPages(snapshot.pages);
        // REST still supports touch during an interruption. The hub owns the live page.
        if (pushCount.current === pushesAtRequestStart) {
          setDashboard(current => current.connection === 'connected'
            ? current : { ...current, activePageId: snapshot.activePageId });
        }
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

  const isHardwareAvailable = dashboard.connection === 'connected' ? dashboard.isHardwareAvailable : undefined;
  const calendarRegistered = pages.some(page => page.id === 'calendar');
  const calendar = useCalendar(calendarRegistered
    && (dashboard.activePageId === 'home' || dashboard.activePageId === 'calendar'
      || (dashboard.activePageId === 'productivity' && productivitySubview === 'focus')));
  const weather = useWeather(pages.some(page => page.id === 'weather')
    && (dashboard.activePageId === 'home' || dashboard.activePageId === 'weather'));
  const fitness = useFitness(pages.some(page => page.id === 'fitness')
    && (dashboard.activePageId === 'home' || dashboard.activePageId === 'fitness'));
  const investments = useInvestments(pages.some(page => page.id === 'investments')
    && (dashboard.activePageId === 'home' || dashboard.activePageId === 'investments'));
  const pageViews = new Map([
    ['home', () => (
      <HomePage
        pages={availablePages}
        navigationPending={status === 'loading'}
        onSelectPage={requestNavigation}
        isHardwareAvailable={isHardwareAvailable}
        refreshVersion={dashboard.playbackRefreshVersion}
        focusRefreshVersion={dashboard.refreshVersion}
        calendar={calendar}
        weather={weather}
        fitness={fitness}
        investments={investments}
      />
    )],
    ['spotify', () => (
      <SpotifyPage refreshVersion={dashboard.playbackRefreshVersion}
        subview={spotifySubview} onSelectSubview={setSpotifySubview} />
    )],
    ['calendar', () => (
      <CalendarPage calendar={calendar} subview={calendarSubview} onSelectSubview={setCalendarSubview}
        selectedDate={calendarDate} onSelectDate={date => {
          setCalendarDate(date);
          setCalendarSubview('day');
        }}
        scrollSteps={dashboard.connection === 'connected' ? dashboard.calendarScrollSteps : undefined} />
    )],
    ['weather', () => (
      <WeatherPage weather={weather} subview={weatherSubview} onSelectSubview={setWeatherSubview} />
    )],
    ['productivity', () => (
      <ProductivityPage refreshVersion={dashboard.refreshVersion}
        subview={productivitySubview} onSelectSubview={setProductivitySubview}
        calendar={calendarRegistered ? calendar : undefined} />
    )],
    ['fitness', () => (
      <FitnessPage fitness={fitness} subview={fitnessSubview} onSelectSubview={setFitnessSubview} />
    )],
    ['investments', () => (
      <InvestmentsPage investments={investments} subview={investmentSubview} onSelectSubview={setInvestmentSubview}
        selectedSymbol={investmentSymbol} onSelectInstrument={symbol => {
          setInvestmentSymbol(symbol);
          setInvestmentSubview('history');
        }} />
    )],
    ['device-settings', () => (
      <SubviewNavigation
        heading={<h1 id="device-settings-heading">{settingsSubview === 'display' ? 'Display' : 'Device Settings'}</h1>}
        label="Settings views"
        activeId={settingsSubview}
        onSelect={setSettingsSubview}
        views={[
          { id: 'services', label: 'Services', content: (
            <DeviceSettingsPage connection={dashboard.connection} isHardwareAvailable={isHardwareAvailable} showHeading={false} />
          ) },
          { id: 'display', label: 'Display', content: <AppearanceSettings {...appearance} /> },
        ]}
      />
    )],
  ]);
  const availablePages = pages.filter(page => pageViews.has(page.id));
  const activePage = availablePages.find(page => page.id === dashboard.activePageId);

  return (
    <>
      <DashboardShell
        palette={appearance.palette}
        pages={availablePages}
        activePageId={activePage?.id}
        navigationPending={status === 'loading'}
        onSelectPage={requestNavigation}
      >
        {status === 'loading' && !activePage && <LoadingState message="Loading dashboard pages…" />}
        {status === 'unavailable' && (
          <ErrorState message="Dashboard navigation unavailable." onRetry={() => requestNavigation()} />
        )}
        {activePage && pageViews.get(activePage.id)?.()}
        {dashboard.connection === 'interrupted' && <p role="status">Dashboard updates interrupted. Reconnecting…</p>}
        {activePage?.id !== 'home' && activePage?.id !== 'device-settings' && dashboard.connection === 'connected' && (
          <p role="status">Hardware: {dashboard.isHardwareAvailable ? 'available' : 'unavailable'}</p>
        )}
      </DashboardShell>
      {import.meta.env.DEV && (
        <HardwareSimulator
          activePage={activePage?.label}
          isHardwareAvailable={isHardwareAvailable}
        />
      )}
    </>
  );
}
