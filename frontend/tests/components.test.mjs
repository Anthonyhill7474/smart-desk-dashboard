import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { after, beforeEach, test } from 'node:test';
import { createWindow } from 'domino';
import { act, createElement, StrictMode, useState } from 'react';
import { createServer } from 'vite';

const window = createWindow('', 'http://127.0.0.1:5173');
const { document } = window;
Object.assign(globalThis, { window, document, IS_REACT_ACT_ENVIRONMENT: true });

const { createRoot } = await import('react-dom/client');

async function render(t, component, { strict = false } = {}) {
  const container = document.createElement('div');
  document.body.appendChild(container);
  const root = createRoot(container);
  t.after(async () => {
    await act(() => root.unmount());
    document.body.removeChild(container);
  });
  const element = createElement(component);
  await act(() => root.render(strict ? createElement(StrictMode, null, element) : element));
  return container;
}

async function renderSpotify(t, options) {
  const { SpotifyPage } = await vite.ssrLoadModule('/src/SpotifyPage.tsx');
  return render(t, function SpotifyFixture() {
    const [subview, onSelectSubview] = useState('playing');
    return createElement(SpotifyPage, { subview, onSelectSubview });
  }, options);
}

const vite = await createServer({
  server: { middlewareMode: true, ws: false, hmr: false, watch: null },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());

const pages = [
  { id: 'home', label: 'Home' },
  { id: 'spotify', label: 'Spotify' },
  { id: 'productivity', label: 'Productivity' },
  { id: 'device-settings', label: 'Device Settings' },
];

function navigationResponse(activePageId) {
  return Response.json({ activePageId, pages });
}

const playbackPath = '/api/playback';
const trackWithArtwork = {
  title: 'Window Signal', artist: 'Copper Meridian', album: 'Quiet Orbit',
  artworkUrl: '/api/playback/artwork/quiet-orbit.png', durationMs: 184_000,
};
const trackWithoutArtwork = {
  title: 'Paper Antenna', artist: 'Marble Current', album: 'Late Reflections',
  artworkUrl: null, durationMs: 212_000,
};
const initialPlayback = {
  track: trackWithArtwork, progressMs: 0, isPlaying: false, volume: 50, device: 'Demo Desk Speaker',
};
const tasksPath = '/api/tasks';
const prioritiesPath = tasksPath + '/priorities';
const emptyPriorities = { date: '2026-12-29', refreshAfterMs: 120_000, priorities: [], availableTasks: [] };
function corruptedTasksResponse() {
  return Response.json({
    type: 'urn:smart-desk-dashboard:problem:task-storage-corrupted',
    title: 'Task storage is corrupted',
    status: 503,
  }, { status: 503, headers: { 'Content-Type': 'application/problem+json; charset=utf-8' } });
}
const settingsPath = '/api/settings';
const initialSettings = { hardwareProvider: 'simulated', isHardwareAvailable: true };
const integrationsPath = '/api/settings/integrations';
const initialIntegrations = { spotify: 'disconnected' };
const focusTimerPath = '/api/focus-timer';
const initialTimer = { sessionId: 0, status: 'Idle', durationSeconds: 1500, remainingMs: 1_500_000 };

const simulatorPath = '/api/simulator/buttons';
const encoderPath = '/api/simulator/encoder';
const mappingsPath = '/api/diagnostics/control-mappings';
const mappings = ['Home', 'Next', 'Previous'].map((action, index) => ({ button: index + 1, action }));

class DashboardSocket {
  static instances = [];
  static OPEN = 1;

  constructor(url) {
    this.url = String(url);
    this.readyState = 0;
    this.sent = [];
    DashboardSocket.instances.push(this);
  }

  send(message) {
    this.sent.push(message);
  }

  receive(...messages) {
    this.onmessage?.({ data: messages.map(message => JSON.stringify(message) + '\u001e').join('') });
  }

  open() {
    this.readyState = DashboardSocket.OPEN;
    this.onopen({});
  }

  async accept(...snapshots) {
    this.open();
    await new Promise(resolve => setImmediate(resolve));
    this.receive({}, ...snapshots);
  }

  disconnect() {
    this.close();
    this.onclose({ wasClean: false, code: 1006 });
  }

  close() {
    this.readyState = 3;
    this.closed = true;
  }
}

// SignalR uses its Node WebSocket dependency during Vite SSR component tests.
const require = createRequire(import.meta.url);
const signalRRequire = createRequire(require.resolve('@microsoft/signalr'));
const websocketModule = signalRRequire.resolve('ws');
const realWebSocket = signalRRequire('ws');
require.cache[websocketModule].exports = DashboardSocket;
after(() => { require.cache[websocketModule].exports = realWebSocket; });
beforeEach(() => {
  DashboardSocket.instances = [];
});

function dashboardUpdate(activePageId, isHardwareAvailable, revision, controlRevision) {
  return { type: 1, target: 'DashboardState', arguments: [{ activePageId, isHardwareAvailable, revision, controlRevision }] };
}

test('DashboardShell renders the app rail and a focusable page region in the development preview', async (t) => {
  const { DashboardShell } = await vite.ssrLoadModule('/src/DashboardShell.tsx');
  const container = await render(t, () => createElement(DashboardShell, {
    pages, activePageId: 'home', navigationPending: false, onSelectPage() {},
  },
    createElement('h1', null, 'Page content')));
  const preview = container.querySelector('.dashboard--preview');
  const home = preview.querySelector('nav[aria-label="Dashboard"] button');
  const page = preview.querySelector('main');

  assert.equal(preview.getAttribute('data-theme'), 'carbon');
  assert.equal(home.textContent, 'Home');
  assert.equal(home.getAttribute('aria-current'), 'page');
  assert.equal(home.getAttribute('type'), 'button');
  assert.equal(home.disabled, false);
  assert.equal(page.getAttribute('tabindex'), '-1');
  assert.equal(page.querySelector('h1').textContent, 'Page content');
});

test('all three shell palettes share mounted navigation and page state', async (t) => {
  const { DashboardShell } = await vite.ssrLoadModule('/src/DashboardShell.tsx');
  let setPalette;

  function View() {
    const [palette, setTheme] = useState('carbon');
    const [value, setValue] = useState('Initial draft');
    setPalette = setTheme;
    return createElement(DashboardShell, {
      palette, pages, activePageId: 'productivity', navigationPending: false, onSelectPage() {},
    }, createElement('input', { value, onInput: event => setValue(event.currentTarget.value) }));
  }

  const container = await render(t, View);
  const dashboard = container.querySelector('.dashboard');
  const activePage = dashboard.querySelector('[aria-current="page"]');
  const draft = dashboard.querySelector('input');
  await act(() => {
    draft.value = 'Edited draft';
    draft.dispatchEvent(new window.Event('input', { bubbles: true }));
  });

  for (const palette of ['paper', 'midnight', 'carbon']) {
    await act(() => setPalette(palette));
    assert.equal(dashboard.getAttribute('data-theme'), palette);
    assert.equal(container.querySelector('[aria-current="page"]'), activePage);
    assert.equal(activePage.textContent, 'Productivity');
    assert.equal(container.querySelector('input'), draft);
    assert.equal(draft.value, 'Edited draft');
  }
});

const preferencesPath = '/api/settings/preferences';
const overnightAppearance = {
  mode: 'automatic', fixedPalette: 'carbon',
  dayPalette: 'midnight', dayStart: '21:00', nightPalette: 'paper', nightStart: '07:00',
};

test('appearance resolves fixed and automatic palettes at local boundaries', async () => {
  const { defaultAppearanceSchedule, readAppearanceSchedule } = await vite.ssrLoadModule('/src/appearance.ts');
  for (const [instant, palette] of [
    ['2026-06-01T20:59:59Z', 'carbon'], // 06:59:59 in Melbourne
    ['2026-06-01T21:00:00Z', 'paper'],
    ['2026-06-02T10:59:59Z', 'paper'],
    ['2026-06-02T11:00:00Z', 'carbon'],
  ]) assert.equal(defaultAppearanceSchedule(new Date(instant)), palette, instant);

  for (const fixedPalette of ['paper', 'carbon', 'midnight']) {
    const schedule = readAppearanceSchedule({ appearance: { ...overnightAppearance, mode: 'fixed', fixedPalette } });
    assert.equal(schedule(new Date('2026-06-01T21:00:00Z')), fixedPalette);
    assert.equal(schedule(new Date('2026-06-02T11:00:00Z')), fixedPalette);
  }

  const schedule = readAppearanceSchedule({ timeZone: 'UTC', appearance: overnightAppearance });
  for (const [time, palette] of [
    ['00:00:00', 'midnight'], ['06:59:59', 'midnight'], ['07:00:00', 'paper'],
    ['20:59:59', 'paper'], ['21:00:00', 'midnight'],
  ]) assert.equal(schedule(new Date(`2026-06-02T${time}Z`)), palette, time);
});

test('automatic appearance evaluates skipped and repeated Melbourne wall times', async () => {
  const { readAppearanceSchedule } = await vite.ssrLoadModule('/src/appearance.ts');
  const schedule = readAppearanceSchedule({ appearance: { ...overnightAppearance, dayStart: '02:30', nightStart: '04:00' } });
  for (const [instant, palette] of [
    ['2026-10-03T15:59:59Z', 'paper'], // 01:59:59 before the spring jump
    ['2026-10-03T16:00:00Z', 'midnight'], // 03:00, past the skipped start
    ['2026-10-03T17:00:00Z', 'paper'],
    ['2026-04-04T15:29:59Z', 'paper'],
    ['2026-04-04T15:30:00Z', 'midnight'], // First 02:30
    ['2026-04-04T16:00:00Z', 'paper'], // Clock rolls back to 02:00
    ['2026-04-04T16:30:00Z', 'midnight'], // Second 02:30
  ]) assert.equal(schedule(new Date(instant)), palette, instant);
});

test('appearance rejects invalid API data including equal starts', async () => {
  const { readAppearanceSchedule } = await vite.ssrLoadModule('/src/appearance.ts');
  for (const body of [
    null, { timeZone: 'Unknown/Zone' }, { appearance: null },
    { appearance: { ...overnightAppearance, dayStart: '7:00' } },
    { appearance: { ...overnightAppearance, dayStart: '07:00' } },
    { appearance: { ...overnightAppearance, mode: 'fixed', dayStart: '07:00' } },
    { appearance: { ...overnightAppearance, nightPalette: 'unknown' } },
  ]) assert.equal(readAppearanceSchedule(body), undefined);
});

test('dashboard refreshes saved appearance, keeps the last valid schedule on failure, and recovers on remount', async (t) => {
  t.mock.timers.enable({ apis: ['Date', 'setInterval'], now: new Date('2026-06-02T10:59:59Z') });
  let saved = { timeZone: 'Australia/Melbourne', appearance: overnightAppearance };
  t.mock.method(globalThis, 'fetch', async url => {
    assert.equal(url, preferencesPath);
    return saved ? Response.json(saved) : new Response(null, { status: 503 });
  });
  const { useDashboardPalette } = await vite.ssrLoadModule('/src/useDashboardPalette.ts');
  const view = () => createElement('span', null, useDashboardPalette().palette);
  const original = await render(t, view);
  assert.equal(original.textContent, 'paper');
  await act(() => t.mock.timers.tick(1000));
  assert.equal(original.textContent, 'midnight');

  saved = { ...saved, timeZone: 'UTC' };
  await act(() => t.mock.timers.tick(29_000));
  assert.equal(original.textContent, 'paper');
  saved = { ...saved, appearance: { ...overnightAppearance, mode: 'fixed', fixedPalette: 'midnight' } };
  await act(() => t.mock.timers.tick(30_000));
  assert.equal(original.textContent, 'midnight');
  const restarted = await render(t, view);
  assert.equal(restarted.textContent, 'midnight');

  saved = null;
  await act(() => t.mock.timers.tick(30_000));
  assert.equal(restarted.textContent, 'midnight');
  const withoutStorage = await render(t, view);
  assert.equal(withoutStorage.textContent, 'carbon');
});

test('appearance edits preview immediately and only a successful Apply replaces the saved schedule', async (t) => {
  t.mock.timers.enable({ apis: ['Date', 'setInterval'], now: new Date('2026-06-02T10:59:59Z') });
  let saved = { timeZone: 'Australia/Melbourne', appearance: overnightAppearance };
  const writes = [];
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === preferencesPath) return Response.json(saved);
    assert.equal(url, `${preferencesPath}/appearance`);
    assert.equal(options.method, 'PUT');
    const appearance = JSON.parse(options.body);
    writes.push(appearance);
    if (writes.length === 1) return new Response(null, { status: 503 });
    if (writes.length === 2) return Response.json({});
    saved = { ...saved, appearance };
    return Response.json(saved);
  });

  const { useDashboardPalette } = await vite.ssrLoadModule('/src/useDashboardPalette.ts');
  const { AppearanceSettings } = await vite.ssrLoadModule('/src/AppearanceSettings.tsx');
  const View = () => {
    const appearance = useDashboardPalette();
    return createElement('div', { 'data-theme': appearance.palette }, createElement(AppearanceSettings, appearance));
  };
  const container = await render(t, View);
  const button = label => Array.from(container.querySelectorAll('button')).find(node => node.textContent === label);
  const palette = () => container.firstChild.getAttribute('data-theme');

  assert.equal(palette(), 'paper');
  await act(() => button('Carbon').click());
  assert.equal(palette(), 'carbon');
  assert.equal(button('Fixed').getAttribute('aria-pressed'), 'true');
  assert.equal(writes.length, 0);
  await act(() => t.mock.timers.tick(1000));
  await act(() => button('Cancel').click());
  assert.equal(palette(), 'midnight');
  assert.equal(button('Automatic').getAttribute('aria-pressed'), 'true');

  await act(() => button('Paper').click());
  await act(() => button('Apply').click());
  assert.equal(palette(), 'paper');
  assert.match(container.textContent, /Could not save appearance/);
  assert.deepEqual(saved.appearance, overnightAppearance);
  await act(() => button('Cancel').click());
  assert.equal(palette(), 'midnight');

  await act(() => button('Carbon').click());
  await act(() => button('Apply').click());
  assert.match(container.textContent, /Could not save appearance/);
  assert.deepEqual(saved.appearance, overnightAppearance);
  await act(() => button('Apply').click());
  assert.match(container.textContent, /Appearance saved/);
  assert.deepEqual(writes, [
    { ...overnightAppearance, mode: 'fixed', fixedPalette: 'paper' },
    { ...overnightAppearance, mode: 'fixed', fixedPalette: 'carbon' },
    { ...overnightAppearance, mode: 'fixed', fixedPalette: 'carbon' },
  ]);
  const reloaded = await render(t, View);
  assert.equal(reloaded.firstChild.getAttribute('data-theme'), 'carbon');
  assert.match(reloaded.textContent, /Current palette · Carbon/);
});

test('palette roles meet the contrast requirements for text, controls and focus', () => {
  const css = readFileSync(new URL('../src/dashboard-theme.css', import.meta.url), 'utf8');
  const luminance = hex => {
    const [r, g, b] = hex.match(/\w{2}/g).map(channel => {
      const value = Number.parseInt(channel, 16) / 255;
      return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };

  for (const palette of ['carbon', 'paper', 'midnight']) {
    const declarations = css.split(`[data-theme="${palette}"] {`)[1].split('}')[0];
    const colors = Object.fromEntries([...declarations.matchAll(/--([a-z-]+): (#[0-9a-f]{6});/gi)]
      .map(([, role, color]) => [role, luminance(color)]));

    function assertContrast(first, second, minimum) {
      const values = [colors[first], colors[second]];
      const ratio = (Math.max(...values) + 0.05) / (Math.min(...values) + 0.05);
      assert.ok(ratio >= minimum, `${palette} ${first}/${second} contrast is ${ratio}`);
    }

    for (const surface of ['background', 'surface', 'surface-raised']) {
      assertContrast('text-primary', surface, 4.5);
      assertContrast('text-secondary', surface, 4.5);
      assertContrast('control-border', surface, 3);
      assertContrast('accent', surface, 3);
    }
    assertContrast('accent', 'surface', 4.5);
    assertContrast('accent-text', 'accent', 4.5);
  }
});

test('App starts on Home and opens all registered modules with the navigation buttons', async (t) => {
  const registered = [...pages.slice(0, 2), { id: 'weather', label: 'Weather' }, ...pages.slice(2)];
  const fetch = t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === tasksPath) return Response.json([]);
    if (url === focusTimerPath) return Response.json(initialTimer);
    if (url === '/api/weather') return Response.json({ status: 'unavailable', forecast: null, lastUpdatedAt: null });
    if (url === '/api/health') {
      return Response.json({ status: 'healthy' });
    }
    assert.equal(url, '/api/navigation');
    return Response.json({
      activePageId: options.method === 'PUT' ? JSON.parse(options.body).pageId : 'home',
      pages: [registered[0], { id: 'unregistered', label: 'Unregistered' }, ...registered.slice(1)],
    });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const buttons = [...container.querySelectorAll('nav[aria-label="Dashboard"] button')];
  const selected = () => [...container.querySelectorAll('nav [aria-current="page"]')]
    .map(button => button.textContent);
  const heading = () => container.querySelector('main h1').textContent;

  assert.deepEqual(buttons.map(button => button.textContent), registered.map(page => page.label));
  assert.deepEqual(selected(), ['Home']);
  assert.equal(heading(), 'Smart Desk Dashboard');
  assert.deepEqual(
    [...container.querySelectorAll('nav[aria-label="Modules"] .home__module > button')].map(button => button.textContent),
    registered.slice(1).map(page => page.label),
  );

  for (const index of [1, 2, 3, 4, 0]) {
    const page = registered[index];
    await act(() => buttons[index].click());
    assert.deepEqual(selected(), [page.label]);
    assert.equal(heading(), { home: 'Smart Desk Dashboard', productivity: 'Focus' }[page.id] ?? page.label);
  }

  const selections = fetch.mock.calls.flatMap(({ arguments: [url, options] }) =>
    url === '/api/navigation' && options.method === 'PUT' ? [JSON.parse(options.body).pageId] : []);
  assert.deepEqual(selections, ['spotify', 'weather', 'productivity', 'device-settings', 'home']);
});

test('Home displays the local date and time and updates both at midnight', async (t) => {
  const { HomePage } = await vite.ssrLoadModule('/src/HomePage.tsx');
  const beforeMidnight = new Date(2026, 11, 29, 23, 59, 59);
  const midnight = new Date(2026, 11, 30);
  t.mock.timers.enable({ apis: ['Date', 'setInterval'], now: beforeMidnight });
  t.mock.method(globalThis, 'fetch', async () => Response.json({ status: 'healthy' }));

  const container = await render(t, () => createElement(HomePage, { pages: [] }), { strict: true });
  const clock = container.querySelector('time');
  const date = new Intl.DateTimeFormat(undefined, { dateStyle: 'full' });
  const time = new Intl.DateTimeFormat(undefined, { timeStyle: 'medium' });
  const verifyClock = instant => {
    assert.equal(clock.getAttribute('datetime'), instant.toISOString());
    assert.equal(clock.querySelector('.home__time').textContent, time.format(instant));
    assert.equal(clock.querySelector('.home__date').textContent, date.format(instant));
  };

  verifyClock(beforeMidnight);
  await act(() => t.mock.timers.tick(1000));
  verifyClock(midnight);
});

test('Home shows live hardware availability and opens each module by touch while hardware is unavailable', async (t) => {
  const selections = [];
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === tasksPath) return Response.json([]);
    if (url === prioritiesPath) return Response.json(emptyPriorities);
    if (url === focusTimerPath) return Response.json(initialTimer);
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    assert.equal(url, '/api/navigation');
    const pageId = options.method === 'PUT' ? JSON.parse(options.body).pageId : 'home';
    if (options.method === 'PUT') selections.push(pageId);
    return navigationResponse(pageId);
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const [socket] = DashboardSocket.instances;
  const status = () => Array.from(container.querySelectorAll('.home__status [role="status"]'), node => node.textContent);
  const shortcuts = () => Array.from(container.querySelectorAll('main nav[aria-label="Modules"] button'));

  assert.deepEqual(status(), ['Backend: healthy', 'Hardware: unknown']);
  await act(() => socket.accept(dashboardUpdate('home', true, 0)));
  assert.ok(status().includes('Hardware: available'));
  await act(() => socket.receive(dashboardUpdate('home', false, 1)));
  assert.ok(status().includes('Hardware: unavailable'));
  assert.deepEqual(shortcuts().map(button => button.textContent), ['Spotify', 'Productivity', 'Device Settings']);

  let revision = 1;
  for (const [index, { id, label }] of pages.slice(1).entries()) {
    const button = shortcuts()[index];
    assert.equal(button.disabled, false);
    await act(() => button.click());
    assert.equal(selections.at(-1), id);
    await act(() => socket.receive(dashboardUpdate(id, false, ++revision)));
    assert.equal(container.querySelector('main h1').textContent, id === 'productivity' ? 'Focus' : label);
    await act(() => socket.receive(dashboardUpdate('home', false, ++revision)));
  }
  assert.deepEqual(selections, ['spotify', 'productivity', 'device-settings']);
});

test('Home shows the latest playback state and task counts when returning from a module', async (t) => {
  let playback = initialPlayback;
  let timer = initialTimer;
  let tasks = [
    { id: '1', title: 'Read the spec', isCompleted: true },
    { id: '2', title: 'Take notes', isCompleted: false },
  ];
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === playbackPath) return Response.json(playback);
    if (url === tasksPath) return Response.json(tasks);
    if (url === prioritiesPath) return Response.json(emptyPriorities);
    if (url === focusTimerPath) return Response.json(timer);
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    assert.equal(url, '/api/navigation');
    return navigationResponse(options.method === 'PUT' ? JSON.parse(options.body).pageId : 'home');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const shortcuts = () => container.querySelector('nav[aria-label="Modules"]');
  const homeButton = container.querySelector('nav[aria-label="Dashboard"] button');

  assert.match(shortcuts().textContent, /Window Signal.*Copper Meridian.*Paused/);
  assert.match(shortcuts().textContent, /1 open task · 1 completed/);
  assert.match(shortcuts().textContent, /25:00 · Ready/);
  assert.match(container.textContent, /Calendar unavailable\..*Weather unavailable\./);
  await act(() => shortcuts().querySelector('button').click());
  assert.equal(container.querySelector('main h1').textContent, 'Spotify');

  playback = { ...initialPlayback, track: trackWithoutArtwork, isPlaying: true };
  tasks = tasks.map(task => ({ ...task, isCompleted: true }));
  timer = { ...initialTimer, status: 'Paused', remainingMs: 900_000 };
  await act(() => homeButton.click());

  assert.match(shortcuts().textContent, /Paper Antenna.*Marble Current.*Playing/);
  assert.match(shortcuts().textContent, /0 open tasks · 2 completed/);
  assert.match(shortcuts().textContent, /15:00 · Paused/);
});

test('Home refreshes playback at the end of the current track', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  let playback = { ...initialPlayback, isPlaying: true, progressMs: trackWithArtwork.durationMs - 1000 };
  t.mock.method(globalThis, 'fetch', async url => {
    if (url === playbackPath) return Response.json(playback);
    assert.equal(url, '/api/health');
    return Response.json({ status: 'healthy' });
  });
  const { HomePage } = await vite.ssrLoadModule('/src/HomePage.tsx');
  const container = await render(t, () => createElement(HomePage, { pages: [pages[1]] }));
  const summary = container.querySelector('.home__module');
  assert.match(summary.textContent, /Playing/);

  playback = { ...playback, isPlaying: false, progressMs: trackWithArtwork.durationMs };
  await act(() => t.mock.timers.tick(1000));
  assert.match(summary.textContent, /Paused/);
});

test('Home keeps clock, status and shortcuts visible when a summary is empty or unavailable', async (t) => {
  const { HomePage } = await vite.ssrLoadModule('/src/HomePage.tsx');
  for (const playbackFails of [false, true]) {
    await t.test(playbackFails ? 'playback unavailable and tasks empty' : 'playback empty and tasks unavailable', async t => {
      t.mock.method(globalThis, 'fetch', async url => {
        if (url === playbackPath) {
          return playbackFails ? new Response(null, { status: 503 }) :
            Response.json({ ...initialPlayback, track: null, device: null });
        }
        if (url === tasksPath) {
          if (playbackFails) return Response.json([]);
          throw new TypeError('Network error');
        }
        if (url === prioritiesPath) return Response.json(emptyPriorities);
        if (url === focusTimerPath) return new Response(null, { status: 503 });
        assert.equal(url, '/api/health');
        return Response.json({ status: 'healthy' });
      });
      const selected = [];
      const container = await render(t, () => createElement(HomePage, {
        pages, isHardwareAvailable: false, onSelectPage: id => selected.push(id),
      }));
      const modules = container.querySelector('nav[aria-label="Modules"]');
      assert.match(modules.textContent, playbackFails ? /Playback unavailable\./ : /No track is playing\./);
      assert.match(modules.textContent, playbackFails ? /No tasks yet\./ : /Tasks unavailable\./);
      assert.match(modules.textContent, /Focus timer unavailable\./);
      assert.ok(container.querySelector('time[datetime]')?.textContent);
      assert.match(container.querySelector('.home__status').textContent, /Backend: healthy.*Hardware: unavailable/);
      const buttons = Array.from(modules.querySelectorAll('button'));
      assert.deepEqual(buttons.map(button => button.textContent), pages.slice(1).map(page => page.label));
      for (const button of buttons) await act(() => button.click());
      assert.deepEqual(selected, pages.slice(1).map(page => page.id));
    });
  }
});

test('Device Settings shows the display timezone and follows simulated hardware availability', async (t) => {
  t.mock.method(globalThis, 'fetch', async url => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    assert.equal(url, '/api/navigation');
    return navigationResponse('device-settings');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const [socket] = DashboardSocket.instances;
  const values = () => Array.from(container.querySelectorAll('section[aria-labelledby="device-settings-heading"] > dl dd'),
    node => node.textContent);
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  assert.deepEqual(values(), ['Simulated', 'Connected', zone]);

  await act(() => socket.accept(dashboardUpdate('device-settings', true, 0)));
  await act(() => socket.receive(dashboardUpdate('device-settings', false, 1)));
  assert.deepEqual(values(), ['Simulated', 'Disconnected', zone]);
  await act(() => socket.receive(dashboardUpdate('device-settings', true, 2)));
  assert.deepEqual(values(), ['Simulated', 'Connected', zone]);
  await act(() => socket.disconnect());
  assert.deepEqual(values(), ['Simulated', 'Unknown', zone]);
});

test('Device Settings can retry an invalid response and shows unavailable hardware', async (t) => {
  let attempts = 0;
  t.mock.method(globalThis, 'fetch', async url => {
    if (url === integrationsPath) return Response.json(initialIntegrations);
    assert.equal(url, settingsPath);
    return Response.json(++attempts === 1
      ? { hardwareProvider: 'unsupported', isHardwareAvailable: false }
      : { hardwareProvider: 'unavailable', isHardwareAvailable: false });
  });
  const { DeviceSettingsPage } = await vite.ssrLoadModule('/src/DeviceSettingsPage.tsx');
  const container = await render(t, () => createElement(DeviceSettingsPage, { connection: 'connecting' }));
  assert.match(container.textContent, /Device settings unavailable/);
  await act(() => Array.from(container.querySelectorAll('button')).find(button => button.textContent === 'Retry').click());
  const values = Array.from(container.querySelectorAll('section[aria-labelledby="device-settings-heading"] > dl dd'),
    node => node.textContent);
  assert.deepEqual(values, ['Unavailable', 'Disconnected', Intl.DateTimeFormat().resolvedOptions().timeZone]);
});

test('Device Settings presents only allowlisted integration states and can refresh independently', async (t) => {
  const privateFields = {
    clientSecret: 'test-only-secret', token: 'test-only-token',
    url: 'https://private.example.test/test-path', responseBody: 'test-only-body',
  };
  let respond;
  const fetchStatus = t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === settingsPath) return Response.json(initialSettings);
    assert.equal(url, integrationsPath);
    assert.equal(options.method ?? 'GET', 'GET');
    assert.equal(options.body, undefined);
    return new Promise(resolve => { respond = resolve; });
  });
  const { DeviceSettingsPage } = await vite.ssrLoadModule('/src/DeviceSettingsPage.tsx');
  const container = await render(t, () => createElement(DeviceSettingsPage, { connection: 'connecting' }));
  const panel = container.querySelector('section[aria-labelledby="integration-status-heading"]');
  const status = () => panel.querySelector('[role="status"]').textContent;
  const refresh = panel.querySelector('button');
  assert.equal(status(), 'Loading…');
  assert.equal(refresh.disabled, true);
  assert.match(container.textContent, /Simulated/);
  assert.match(panel.textContent, /Spotify/);

  const states = [
    ['configured', 'Configured'], ['disconnected', 'Disconnected'], ['loading', 'Loading…'],
    ['available', 'Available'], ['stale', 'Stale'], ['error', 'Error'],
  ];
  for (const [state, label] of states) {
    await act(() => respond(Response.json({ spotify: state, ...privateFields })));
    assert.equal(status(), label);
    assert.equal(refresh.disabled, false);
    for (const value of Object.values(privateFields)) assert.ok(!container.textContent.includes(value));
    await act(() => refresh.click());
    assert.equal(status(), 'Loading…');
  }

  await act(() => respond(Response.json({ spotify: privateFields.url, ...privateFields })));
  assert.equal(status(), 'Status unavailable');
  assert.ok(!container.textContent.includes(privateFields.url));
  await act(() => refresh.click());
  await act(() => respond(Response.json(privateFields, { status: 500 })));
  assert.equal(status(), 'Status unavailable');
  for (const value of Object.values(privateFields)) assert.ok(!container.textContent.includes(value));
  assert.equal(fetchStatus.mock.calls.filter(call => call.arguments[0] === settingsPath).length, 1);
  assert.equal(panel.querySelectorAll('input').length, 0);
});

test('Spotify renders playback and updates it through the touch controls', async (t) => {
  t.mock.timers.enable({ apis: ['setInterval'] });
  let now = 0;
  t.mock.method(performance, 'now', () => now);
  let playback = initialPlayback;
  const expectedActions = [
    ['play', { isPlaying: true, progressMs: 12_000 }],
    ['pause', { isPlaying: false, progressMs: 14_000 }],
    ['next', { track: trackWithoutArtwork, progressMs: 0 }],
    ['previous', { track: trackWithArtwork }],
  ];
  const fetch = t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === playbackPath) return Response.json(playback);
    if (url === playbackPath + '/volume') {
      assert.equal(options.method, 'PUT');
      assert.equal(options.headers['Content-Type'], 'application/json');
      playback = { ...playback, volume: JSON.parse(options.body).volume };
    } else {
      const [action, changes] = expectedActions.shift();
      assert.equal(url, playbackPath + '/' + action);
      assert.equal(options.method, 'POST');
      playback = { ...playback, ...changes };
    }
    return Response.json(playback);
  });
  const container = await renderSpotify(t);
  const messages = () => container.textContent;
  const times = () => Array.from(container.querySelectorAll('.playback__times span'), node => node.textContent);
  const artwork = () => container.querySelector('img')?.getAttribute('src');
  const button = label => Array.from(container.querySelectorAll('button'))
    .find(node => (node.getAttribute('aria-label') ?? node.textContent.trim()) === label);
  const tap = async label => {
    await act(() => button(label).click());
  };

  for (const label of ['Window Signal', 'Copper Meridian', 'Quiet Orbit', 'Paused · Demo Desk Speaker']) {
    assert.ok(messages().includes(label));
  }
  assert.match(messages(), /Volume 50%/);
  assert.equal(artwork(), trackWithArtwork.artworkUrl);
  assert.deepEqual(times(), ['0:00', '3:04']);

  await tap('Play');
  assert.match(messages(), /Playing/);
  assert.deepEqual(times(), ['0:12', '3:04']);
  await act(() => {
    now += 2000;
    t.mock.timers.tick(2000);
  });
  assert.deepEqual(times(), ['0:14', '3:04']);
  await tap('Pause');
  assert.match(messages(), /Paused/);
  await act(() => {
    now += 1000;
    t.mock.timers.tick(1000);
  });
  assert.deepEqual(times(), ['0:14', '3:04']);

  await tap('Next');
  assert.match(messages(), /Paper Antenna.*Marble Current.*Late Reflections/);
  assert.match(messages(), /Artwork unavailable/);
  assert.equal(artwork(), undefined);
  assert.deepEqual(times(), ['0:00', '3:32']);
  await tap('Previous');
  assert.match(messages(), /Window Signal/);
  assert.equal(artwork(), trackWithArtwork.artworkUrl);
  await act(() => container.querySelector('img').dispatchEvent(new window.Event('error')));
  assert.match(messages(), /Artwork unavailable/);

  await tap('Raise volume');
  assert.match(messages(), /Volume 55%/);
  await tap('Lower volume');
  assert.match(messages(), /Volume 50%/);
  assert.deepEqual(fetch.mock.calls.slice(-2).map(({ arguments: [, options] }) => JSON.parse(options.body)),
    [{ volume: 55 }, { volume: 50 }]);
  assert.deepEqual(expectedActions, []);
});

test('Lyrics follow authoritative samples through play, pause, resume, seeks and track changes', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  let now = 0;
  t.mock.method(performance, 'now', () => now);
  const demoTrack = { ...trackWithArtwork, lyricsFixtureId: 'window-signal' };
  let playback = { ...initialPlayback, track: demoTrack };
  let holdRead = false;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === playbackPath) {
      if (holdRead) await new Promise(resolve => options.signal.addEventListener('abort', resolve, { once: true }));
      return Response.json(playback);
    }
    assert.ok(url === playbackPath + '/play' || url === playbackPath + '/pause');
    return Response.json(playback);
  });
  const container = await renderSpotify(t);
  const tap = label => act(() => Array.from(container.querySelectorAll('button'))
    .find(node => node.textContent === label).click());
  const tick = async elapsed => {
    now += elapsed;
    await act(() => t.mock.timers.tick(elapsed));
  };
  const line = () => container.querySelector('[aria-current="true"]')?.textContent;
  await tap('Lyrics');
  assert.equal(line(), 'The copper latch is warm');

  playback = { ...playback, isPlaying: true };
  await tap('Play');
  await tick(2_000);
  assert.equal(line(), 'One window borrows daylight');
  playback = { ...playback, isPlaying: false, progressMs: 2_500 };
  await tap('Pause');
  await tick(4_600);
  assert.equal(line(), 'One window borrows daylight');

  playback = { ...playback, isPlaying: true };
  await tap('Play');
  await tick(4_500);
  assert.match(line(), /^A paper compass/);
  playback = { ...playback, isPlaying: false, progressMs: 95_000 };
  await tick(500);
  assert.equal(line(), 'The window holds a square of blue');
  playback = { ...playback, progressMs: 0 };
  await tick(5_000);
  assert.equal(line(), 'The copper latch is warm');

  holdRead = true;
  await tick(5_000);
  await tick(10_000);
  assert.equal(line(), undefined);
  assert.match(container.textContent, /Lyrics timing is stale/);
  holdRead = false;
  playback = { ...playback, track: trackWithoutArtwork };
  await tap('Refresh playback');
  assert.equal(line(), undefined);
  assert.match(container.textContent, /Lyrics are unavailable for this track/);

  playback = { ...playback, track: demoTrack, isSpotify: true };
  await tap('Playing');
  await tap('Play');
  await tap('Lyrics');
  assert.equal(line(), undefined);
});

test('Lyrics show a fallback when the playback response is missing timing', async (t) => {
  t.mock.method(globalThis, 'fetch', async url => {
    if (url === integrationsPath) return Response.json(initialIntegrations);
    return Response.json({ ...initialPlayback, progressMs: undefined });
  });
  const container = await renderSpotify(t);
  const lyrics = Array.from(container.querySelectorAll('[role="tab"]')).find(node => node.textContent === 'Lyrics');
  await act(() => lyrics.click());
  assert.match(container.textContent, /Lyrics timing is unavailable/);
  assert.equal(container.querySelectorAll('[aria-current="true"]').length, 0);
});

test('Spotify reports a failed action, supports retry, and keeps the other pages accessible', async (t) => {
  let idle = false;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    if (url === focusTimerPath) return Response.json(initialTimer);
    if (url === playbackPath + '/play') return new Response(null, { status: 503 });
    if (url === playbackPath) {
      return Response.json(idle ? { ...initialPlayback, track: null, device: null } : initialPlayback);
    }
    assert.equal(url, '/api/navigation');
    return navigationResponse(options.method === 'PUT' ? JSON.parse(options.body).pageId : 'spotify');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const main = container.querySelector('main');
  const click = (parent, label) => act(() => Array.from(parent.querySelectorAll('button'))
    .find(button => button.textContent === label).click());
  const nav = container.querySelector('nav[aria-label="Dashboard"]');

  await click(main, 'Play');
  assert.match(main.textContent, /Playback unavailable/);
  assert.match(main.textContent, /Window Signal/);
  assert.ok(Array.from(main.querySelectorAll('.playback__controls button')).every(button => button.disabled));
  await click(nav, 'Productivity');
  assert.equal(main.querySelector('h1').textContent, 'Focus');
  assert.doesNotMatch(main.textContent, /Playback unavailable/);

  await click(nav, 'Spotify');
  await click(main, 'Play');
  idle = true;
  await click(main, 'Retry');
  assert.match(main.textContent, /No track is playing/);
  assert.match(main.textContent, /Artwork unavailable/);
  assert.doesNotMatch(main.textContent, /Playback unavailable/);
  assert.equal(main.querySelectorAll('.playback__controls').length, 0);
  await click(nav, 'Home');
  assert.equal(main.querySelector('h1').textContent, 'Smart Desk Dashboard');
});

test('Productivity configures the duration and starts, pauses, resumes and resets the timer', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const configured = { ...initialTimer, durationSeconds: 1560, remainingMs: 1_560_000 };
  const started = { ...configured, sessionId: 1, status: 'Running' };
  const running = { ...started, remainingMs: 1_558_900 };
  const expectedRequests = [
    ['', undefined, initialTimer],
    ['/duration', 'PUT', configured],
    ['/start', 'POST', started],
    ['', undefined, running],
    ['/pause', 'POST', { ...running, status: 'Paused' }],
    ['/resume', 'POST', running],
    ['/reset', 'POST', { ...configured, sessionId: 1 }],
  ];
  const fetch = t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === tasksPath) return Response.json([]);
    if (url === prioritiesPath) return Response.json(emptyPriorities);
    const [path, method, response] = expectedRequests.shift();
    assert.equal(url, focusTimerPath + path);
    assert.equal(options.method, method);
    if (method === 'PUT') assert.deepEqual(JSON.parse(options.body), { durationSeconds: 1560 });
    return Response.json(response);
  });
  const container = await renderProductivity(t);
  const duration = container.querySelector('#focus-duration');
  const durationControls = container.querySelector('.focus-timer fieldset');
  const timerCalls = () => fetch.mock.calls.filter(({ arguments: [url] }) => url.startsWith(focusTimerPath));
  const button = label => Array.from(container.querySelectorAll('button'))
    .find(node => (node.getAttribute('aria-label') ?? node.textContent) === label);
  const tap = label => act(() => button(label).click());
  const time = () => container.querySelector('[role="timer"]').textContent;
  const submit = () => act(() => container.querySelector('.focus-timer form').dispatchEvent(
    new window.Event('submit', { bubbles: true, cancelable: true })));

  assert.equal(time(), '25:00');
  assert.equal(duration.value, '1500');
  await act(() => {
    duration.value = '1.5';
    duration.dispatchEvent(new window.Event('input', { bubbles: true }));
  });
  assert.ok(button('Set duration').disabled);
  await submit();
  assert.equal(timerCalls().length, 1);
  await tap('Add one minute');
  assert.equal(duration.value, '1560');
  assert.equal(button('Set duration').disabled, false);
  await submit();
  assert.equal(time(), '26:00');
  await tap('Start');
  assert.ok(durationControls.disabled);
  await act(() => t.mock.timers.tick(1_000));
  assert.equal(time(), '25:59');
  await tap('Pause');
  assert.match(container.textContent, /Paused/);
  await act(() => t.mock.timers.tick(5_000));
  assert.equal(time(), '25:59');
  assert.equal(timerCalls().length, 5);
  await tap('Resume');
  assert.match(container.textContent, /Focusing/);
  await tap('Reset');
  assert.equal(time(), '26:00');
  assert.equal(durationControls.disabled, false);
  assert.deepEqual(expectedRequests, []);
});

test('Productivity reloads elapsed time and persistent completion after navigating away', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: 10_000 });
  const durationSeconds = 5;
  let deadline;
  let reads = 0;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === '/api/navigation') {
      return navigationResponse(options.method === 'PUT' ? JSON.parse(options.body).pageId : 'productivity');
    }
    if (url === tasksPath) return Response.json([]);
    if (url === `${focusTimerPath}/start`) {
      assert.equal(options.method, 'POST');
      deadline = Date.now() + durationSeconds * 1000;
    } else {
      assert.equal(url, focusTimerPath);
      assert.equal(options.method, undefined);
      reads++;
    }
    const remainingMs = deadline === undefined ? durationSeconds * 1000 : Math.max(0, deadline - Date.now());
    const status = deadline === undefined ? 'Idle' : remainingMs > 0 ? 'Running' : 'Completed';
    return Response.json({ sessionId: deadline === undefined ? 0 : 1, durationSeconds, remainingMs, status });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const tap = label => act(() => Array.from(container.querySelectorAll('button'))
    .find(node => node.textContent === label).click());
  const timer = () => container.querySelector('[role="timer"]');

  await tap('Start');
  assert.equal(timer().textContent, '0:05');
  await tap('Device Settings');
  assert.ok(!timer());
  await act(() => t.mock.timers.tick(2_000));
  assert.equal(reads, 1);
  await tap('Productivity');
  assert.equal(timer().textContent, '0:03');

  await tap('Device Settings');
  await act(() => t.mock.timers.tick(4_000));
  assert.equal(reads, 2);
  await tap('Productivity');
  assert.equal(timer().textContent, '0:00');
  assert.equal(container.querySelector('[role="status"][data-status="Completed"]').textContent, 'Focus session complete');
  await act(() => t.mock.timers.tick(2_000));
  assert.equal(reads, 3);
});

test('Productivity reloads timer state after a failed action', async (t) => {
  const running = { ...initialTimer, sessionId: 1, status: 'Running', remainingMs: 1_499_000 };
  let snapshot = initialTimer;
  const fetch = t.mock.method(globalThis, 'fetch', async url => {
    if (url === tasksPath) return Response.json([]);
    if (url === prioritiesPath) return Response.json(emptyPriorities);
    if (url === `${focusTimerPath}/start`) {
      snapshot = running;
      return new Response(null, { status: 503 });
    }
    assert.equal(url, focusTimerPath);
    return Response.json(snapshot);
  });
  const container = await renderProductivity(t);
  const button = label => Array.from(container.querySelectorAll('button')).find(node => node.textContent === label);

  await act(() => button('Start').click());
  assert.match(container.textContent, /Focus timer unavailable/);
  assert.ok(button('Start').disabled);
  await act(() => button('Retry').click());
  assert.equal(container.querySelector('[role="timer"]').textContent, '24:59');
  assert.equal(button('Pause').disabled, false);
  assert.equal(button('Retry'), undefined);
  assert.deepEqual(fetch.mock.calls.map(({ arguments: [url] }) => url).filter(url => url.startsWith(focusTimerPath)),
    [focusTimerPath, `${focusTimerPath}/start`, focusTimerPath]);
});

test('Focus and Home show today’s priorities and the next sample event independently', async (t) => {
  const event = { id: 'planning', kind: 'timed', seriesId: null, title: 'Sample planning',
    start: '2026-12-29T13:00:00+11:00', end: '2026-12-29T13:30:00+11:00',
    eventTimeZone: 'Australia/Melbourne' };
  let priorities = [
    { id: 'review', title: 'Review fixture notes', isCompleted: true },
    { id: 'check', title: 'Check fixture notes', isCompleted: false },
  ];
  let calendarStatus = 'available';
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === '/api/navigation') return Response.json({
      activePageId: options.method === 'PUT' ? JSON.parse(options.body).pageId : 'productivity',
      pages: [...pages, { id: 'calendar', label: 'Calendar' }],
    });
    if (url === prioritiesPath) return priorities
      ? Response.json({ ...emptyPriorities, priorities }) : new Response(null, { status: 503 });
    if (url === '/api/calendar') return Response.json({
      status: calendarStatus, date: '2026-12-29', endDateExclusive: '2027-01-05',
      displayTimeZone: 'Australia/Melbourne', today: calendarStatus === 'available' ? [event] : [],
      upcoming: calendarStatus === 'available' ? [event] : [],
    });
    if (url === focusTimerPath) return Response.json(initialTimer);
    if (url === tasksPath) return Response.json([]);
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    return new Response(null, { status: 404 });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const prioritySummary = () => container.querySelector('.priority-summary');
  const calendarSummary = () => container.querySelector('.calendar-summary');

  assert.match(prioritySummary().textContent, /1 of 2 complete · 1 open/);
  assert.equal(prioritySummary().querySelectorAll('li').length, 2);
  assert.equal(prioritySummary().querySelector('progress').getAttribute('value'), '1');
  assert.match(calendarSummary().textContent, /13:00.*Sample planning.*Sample calendar/);
  assert.equal(container.querySelector('[role="timer"]').textContent, '25:00');

  priorities = [];
  calendarStatus = 'empty';
  const navigate = label => act(() => Array.from(container.querySelectorAll('nav[aria-label="Dashboard"] button'))
    .find(button => button.textContent === label).click());
  await navigate('Home');
  assert.match(prioritySummary().textContent, /No priorities today/);
  assert.match(calendarSummary().textContent, /Sample planning/);
  // Home and Focus share the existing calendar poller. Enter a different page to restart it.
  await navigate('Spotify');
  await navigate('Productivity');
  assert.match(calendarSummary().textContent, /No upcoming events/);
  assert.match(prioritySummary().textContent, /No priorities today/);

  priorities = null;
  calendarStatus = 'unavailable';
  await navigate('Spotify');
  await navigate('Productivity');
  assert.match(prioritySummary().textContent, /Daily priorities are unavailable/);
  assert.match(calendarSummary().textContent, /Calendar unavailable/);
  assert.ok(calendarSummary().querySelector('time'));
  assert.equal(container.querySelector('[role="timer"]').textContent, '25:00');
});

async function renderProductivity(t, initialView = 'focus') {
  const { ProductivityPage } = await vite.ssrLoadModule('/src/ProductivityPage.tsx');
  return render(t, function ProductivityFixture() {
    const [subview, onSelectSubview] = useState(initialView);
    return createElement(ProductivityPage, { subview, onSelectSubview });
  });
}

function selectProductivityView(container, label) {
  return act(() => Array.from(container.querySelectorAll('[role="tab"]'))
    .find(tab => tab.textContent === label).click());
}

function taskControls(container) {
  const panel = container.querySelector('.local-tasks');
  const input = panel.querySelector('#local-task-title');
  const tap = label => act(() => Array.from(panel.querySelectorAll('button'))
    .find(button => (button.getAttribute('aria-label') ?? button.textContent) === label).click());
  return {
    panel, input, tap,
    async enterTitle(title) {
      await act(() => {
        input.value = title;
        input.dispatchEvent(new window.Event('input', { bubbles: true }));
      });
    },
    submit: () => act(() => panel.querySelector('form').dispatchEvent(
      new window.Event('submit', { bubbles: true, cancelable: true }))),
  };
}

test('Productivity manages local tasks and restores the saved list on a fresh load', async (t) => {
  let saved = [{ id: 'old', title: 'Old task', isCompleted: false }];
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (url, { method = 'GET', body }) => {
    if (url === focusTimerPath) return Response.json(initialTimer);
    requests.push([method, url]);
    if (method === 'GET' && url === tasksPath) return Response.json(saved);
    if (method === 'POST' && url === tasksPath) {
      assert.deepEqual(JSON.parse(body), { title: 'Water the plants' });
      const task = { id: 'new', title: 'Water the plants', isCompleted: false };
      saved.push(task);
      return Response.json(task, { status: 201 });
    }
    if (method === 'PUT' && url === `${tasksPath}/new/complete`) {
      saved[1].isCompleted = true;
      return Response.json(saved[1]);
    }
    assert.deepEqual([method, url], ['DELETE', `${tasksPath}/old`]);
    saved = saved.filter(task => task.id !== 'old');
    return new Response(null, { status: 204 });
  });
  await t.test('create, complete and remove with the task controls', async (step) => {
    const container = await renderProductivity(step, 'tasks');
    const { panel, input, enterTitle, submit, tap } = taskControls(container);
    assert.match(panel.textContent, /0 of 1 complete/);
    assert.match(panel.textContent, /Old task/);
    await enterTitle('  Water the plants  ');
    await submit();
    assert.equal(input.value, '');
    assert.deepEqual(Array.from(panel.querySelectorAll('li span'), span => span.textContent),
      ['Old task', 'Water the plants']);
    await tap('Complete Water the plants');
    assert.match(panel.textContent, /Water the plantsCompleted/);
    assert.match(panel.textContent, /1 of 2 complete/);
    assert.ok(!panel.querySelector('[aria-label="Complete Water the plants"]'));
    await tap('Remove Old task');
    assert.doesNotMatch(panel.textContent, /Old task/);
    assert.match(panel.textContent, /1 of 1 complete/);
    assert.deepEqual(requests, [
      ['GET', tasksPath], ['POST', tasksPath], ['PUT', `${tasksPath}/new/complete`],
      ['DELETE', `${tasksPath}/old`],
    ]);
  });

  await t.test('read persisted tasks when the page mounts again', async (step) => {
    const container = await renderProductivity(step, 'tasks');
    const { panel } = taskControls(container);
    assert.equal(panel.querySelectorAll('li').length, 1);
    assert.match(panel.querySelector('li').textContent, /Water the plantsCompleted/);
    assert.ok(!panel.querySelector('[aria-label="Complete Water the plants"]'));
    assert.deepEqual(requests.at(-1), ['GET', tasksPath]);
    assert.equal(requests.length, 5);
  });
});

test('Productivity shows an empty list and retries a failed save with the original title', async (t) => {
  let attempts = 0;
  const retry = Promise.withResolvers();
  t.mock.method(globalThis, 'fetch', async (url, { method, body }) => {
    if (url === focusTimerPath) return Response.json(initialTimer);
    assert.equal(url, tasksPath);
    if (!method) return Response.json([]);
    assert.equal(method, 'POST');
    assert.deepEqual(JSON.parse(body), { title: 'Write notes' });
    if (++attempts === 1) return new Response(null, { status: 503 });
    return retry.promise;
  });
  const container = await renderProductivity(t, 'tasks');
  const { panel, input, enterTitle, submit, tap } = taskControls(container);

  assert.match(panel.textContent, /No tasks yet/);
  await enterTitle('   ');
  assert.ok(panel.querySelector('[type="submit"]').disabled);
  await submit();
  assert.equal(attempts, 0);
  await enterTitle('Write notes');
  await submit();
  assert.match(panel.textContent, /Could not save the task/);
  assert.equal(input.value, 'Write notes');
  assert.equal(panel.querySelectorAll('li').length, 0);
  await tap('Retry');
  assert.equal(attempts, 2);
  assert.ok(input.disabled);
  await submit();
  assert.equal(attempts, 2);
  await act(() => retry.resolve(Response.json(
    { id: 'notes', title: 'Write notes', isCompleted: false }, { status: 201 })));
  assert.equal(input.value, '');
  assert.match(panel.querySelector('li').textContent, /Write notes/);
  assert.doesNotMatch(panel.textContent, /Could not save|No tasks yet/);
  await selectProductivityView(container, 'Focus');
  assert.equal(container.querySelector('.focus-timer__primary').disabled, false);
});

test('Task storage corruption allows timer, navigation and playback actions and retries the task list', async (t) => {
  let recovered = false;
  let timer = initialTimer;
  let playback = initialPlayback;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === '/api/navigation') {
      return navigationResponse(options.method === 'PUT' ? JSON.parse(options.body).pageId : 'productivity');
    }
    if (url === tasksPath) {
      return recovered
        ? Response.json([{ id: 'restored', title: 'Recovered task', isCompleted: true }])
        : corruptedTasksResponse();
    }
    if (url === `${focusTimerPath}/start`) timer = { ...timer, sessionId: 1, status: 'Running' };
    if (url === focusTimerPath || url === `${focusTimerPath}/start`) return Response.json(timer);
    if (url === `${playbackPath}/play`) playback = { ...playback, isPlaying: true };
    assert.ok(url === playbackPath || url === `${playbackPath}/play`);
    return Response.json(playback);
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const tap = label => act(() => Array.from(container.querySelectorAll('button'))
    .find(node => (node.getAttribute('aria-label') ?? node.textContent) === label).click());
  await selectProductivityView(container, 'Tasks');
  const { panel } = taskControls(container);
  assert.match(panel.textContent, /Task storage is corrupted/);
  assert.match(panel.textContent, /back up tasks\.json before repairing it or restoring a valid backup/);
  assert.doesNotMatch(panel.textContent, /No tasks yet/);
  assert.equal(panel.querySelectorAll('form').length, 0);

  await tap('Retry');
  assert.match(panel.textContent, /Task storage is corrupted/);
  await selectProductivityView(container, 'Focus');
  await tap('Start');
  assert.equal(container.querySelector('[data-status="Running"]').textContent, 'Focusing');
  await selectProductivityView(container, 'Tasks');
  await tap('Spotify');
  assert.equal(container.querySelector('main h1').textContent, 'Spotify');
  await tap('Play');
  assert.match(container.querySelector('main').textContent, /Playing · Demo Desk Speaker/);
  await tap('Productivity');
  assert.match(taskControls(container).panel.textContent, /Task storage is corrupted/);

  recovered = true;
  await tap('Retry');
  assert.match(taskControls(container).panel.querySelector('li').textContent, /Recovered task.*Completed/);
  assert.doesNotMatch(taskControls(container).panel.textContent, /Task storage is corrupted/);
});

test('Corruption during a save reloads tasks on retry and preserves the draft', async (t) => {
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (url, { method = 'GET' }) => {
    if (url === focusTimerPath) return Response.json(initialTimer);
    assert.equal(url, tasksPath);
    requests.push(method);
    return method === 'POST' ? corruptedTasksResponse() : Response.json([]);
  });
  const container = await renderProductivity(t, 'tasks');
  const { panel, enterTitle, submit, tap } = taskControls(container);
  await enterTitle('Keep this draft');
  await submit();
  assert.match(panel.textContent, /Task storage is corrupted/);
  await tap('Retry');
  assert.deepEqual(requests, ['GET', 'POST', 'GET']);
  assert.equal(taskControls(container).input.value, 'Keep this draft');
});

test('Daily priorities show an empty list, preserve confirmed updates and recover after a failed write', async (t) => {
  const path = tasksPath + '/priorities';
  const date = '2026-12-29';
  const task = { id: 'review', title: 'Review the dashboard', isCompleted: false };
  let assigned = false;
  let fail = false;
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (url, { method = 'GET' }) => {
    requests.push([method, url]);
    if (method !== 'GET') {
      assert.equal(url, path + '/' + date + '/' + task.id);
      if (fail) throw new Error('Synthetic connection failure');
      assigned = method === 'PUT';
    } else {
      assert.equal(url, path);
    }
    return Response.json({
      date, refreshAfterMs: 120_000, priorities: assigned ? [{ ...task, isCompleted: true }] : [],
      availableTasks: assigned ? [] : [task],
    });
  });
  const container = await renderProductivity(t, 'priorities');
  const panel = container.querySelector('[role="tabpanel"]:not([hidden])');
  const choose = panel.querySelector('select');
  const button = label => Array.from(panel.querySelectorAll('button'))
    .find(element => (element.getAttribute('aria-label') ?? element.textContent) === label);
  assert.match(panel.textContent, /No priorities today/);
  assert.equal(button('Add priority').disabled, true);
  await act(() => {
    choose.value = task.id;
    choose.dispatchEvent(new window.Event('change', { bubbles: true }));
  });
  assert.equal(button('Add priority').disabled, false);
  await act(() => panel.querySelector('form').dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true })));
  assert.match(panel.querySelector('li').textContent, /Review the dashboard.*Completed/);

  fail = true;
  const remove = 'Remove priority for Review the dashboard';
  await act(() => button(remove).click());
  assert.match(panel.textContent, /Could not update daily priorities/);
  assert.match(panel.textContent, /Showing the last loaded list/);
  assert.equal(button(remove).disabled, true);

  fail = false;
  await act(() => button('Retry').click());
  assert.equal(button(remove).disabled, false);
  await act(() => button(remove).click());
  assert.match(panel.textContent, /No priorities today/);
  assert.deepEqual(requests.map(([method]) => method), ['GET', 'PUT', 'DELETE', 'GET', 'DELETE']);
});

test('App follows the backend snapshot before and after a selection request', async (t) => {
  const selection = Promise.withResolvers();
  let selectionRequests = 0;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === tasksPath) return Response.json([]);
    if (url === focusTimerPath) return Response.json(initialTimer);
    if (url === '/api/navigation' && options.method === 'PUT') {
      selectionRequests++;
      return selection.promise;
    }
    return navigationResponse('device-settings');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const selected = () => container.querySelector('nav [aria-current="page"]').textContent;
  const heading = () => container.querySelector('main h1').textContent;

  assert.equal(heading(), 'Device Settings');
  assert.equal(selected(), 'Device Settings');

  const spotify = [...container.querySelectorAll('nav button')].find(button => button.textContent === 'Spotify');
  await act(() => spotify.click());
  assert.equal(heading(), 'Device Settings');
  assert.equal(selected(), 'Device Settings');
  assert.equal(spotify.disabled, false, 'The rail button remains keyboard-focusable while pending');
  assert.equal(spotify.getAttribute('aria-disabled'), 'true');
  await act(() => spotify.click());
  assert.equal(selectionRequests, 1);

  await act(() => selection.resolve(navigationResponse('productivity')));
  assert.equal(heading(), 'Focus');
  assert.equal(selected(), 'Productivity');
  assert.equal(spotify.hasAttribute('aria-disabled'), false);
  assert.ok(container.contains(spotify), 'The rail button stays mounted after selection');
});

test('App can retry loading navigation after a failed request', async (t) => {
  let navigationRequests = 0;
  t.mock.method(globalThis, 'fetch', async url => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === preferencesPath) return Response.json({ timeZone: 'Australia/Melbourne' });
    if (url === playbackPath) return Response.json(initialPlayback);
    assert.equal(url, '/api/navigation');
    if (navigationRequests++ === 0) return new Response(null, { status: 503 });
    return navigationResponse('spotify');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);

  assert.equal(container.querySelector('[role="status"]').textContent, 'Dashboard navigation unavailable.');
  await act(() => container.querySelector('main button').click());
  assert.equal(container.querySelector('main h1').textContent, 'Spotify');
  assert.equal(container.querySelector('nav [aria-current="page"]').textContent, 'Spotify');
});

test('App remembers the Spotify view without sending it to the backend', async (t) => {
  const selections = [];
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === preferencesPath) return Response.json({ timeZone: 'Australia/Melbourne' });
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    assert.equal(url, '/api/navigation');
    if (options.method !== 'PUT') return navigationResponse('spotify');
    const { pageId } = JSON.parse(options.body);
    selections.push(pageId);
    return navigationResponse(pageId);
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const selected = () => container.querySelector('[role="tab"][aria-selected="true"]')?.textContent;
  const activate = label => Array.from(container.querySelectorAll('button')).find(button => button.textContent === label);

  assert.equal(selected(), 'Playing');
  await act(() => activate('Devices').click());
  assert.equal(selected(), 'Devices');
  assert.match(container.querySelector('main').textContent, /Device selection is unavailable/);
  assert.deepEqual(selections, []);
  await act(() => activate('Device Settings').click());
  assert.equal(selected(), 'Services');
  await act(() => activate('Display').click());
  assert.equal(selected(), 'Display');
  await act(() => activate('Spotify').click());
  assert.equal(selected(), 'Devices');
  assert.deepEqual(selections, ['device-settings', 'spotify']);

  const fresh = await render(t, App);
  assert.equal(fresh.querySelector('[role="tab"][aria-selected="true"]').textContent, 'Playing');
});

test('App follows live dashboard updates and replaces stale state once on reconnect', async (t) => {
  t.mock.timers.enable({ apis: ['Date', 'setTimeout', 'setInterval'] });
  const delayedTouch = Promise.withResolvers();
  const fetch = t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === settingsPath) return Response.json(initialSettings);
    if (url === integrationsPath) return Response.json(initialIntegrations);
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === tasksPath) return Response.json([]);
    if (url === prioritiesPath) return Response.json(emptyPriorities);
    if (url === focusTimerPath) return Response.json(initialTimer);
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    assert.equal(url, '/api/navigation');
    return options.method === 'PUT' ? delayedTouch.promise : navigationResponse('home');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App, { strict: true });
  const active = () => container.querySelector('nav [aria-current="page"]').textContent;
  const status = () => [...container.querySelectorAll('[role="status"]')].map(node => node.textContent);
  const [strictModeProbe, first] = DashboardSocket.instances;
  // If the browser completes this upgrade after unmount, SignalR closes it.
  await act(() => strictModeProbe.accept(dashboardUpdate('productivity', false, 99)));
  assert.equal(strictModeProbe.closed, true);
  assert.equal(active(), 'Home');
  assert.equal(first.url, 'ws://127.0.0.1:5173/api/dashboard/updates');

  await act(() => first.accept(dashboardUpdate('home', true, 6)));
  assert.equal(first.sent[0], '{"protocol":"json","version":1}\u001e');
  const firstSendCount = first.sent.length;
  assert.ok(status().includes('Hardware: available'));
  const initialFetchCount = fetch.mock.callCount();
  await act(() => first.receive(dashboardUpdate('spotify', true, 7)));
  assert.equal(active(), 'Spotify');
  assert.equal(container.querySelector('main h1').textContent, 'Spotify');
  assert.equal(container.querySelector('main h2').textContent, trackWithArtwork.title);
  assert.deepEqual(fetch.mock.calls.slice(initialFetchCount).map(({ arguments: [url] }) => url),
    [playbackPath, integrationsPath, playbackPath, integrationsPath]);

  await act(() => container.querySelector('nav button').click());
  await act(() => first.disconnect());
  assert.ok(status().includes('Dashboard updates interrupted. Reconnecting…'));
  assert.equal(active(), 'Spotify');
  assert.equal(first.closed, true);

  await act(() => t.mock.timers.tick(2_000));
  assert.equal(DashboardSocket.instances.length, 3);
  const second = DashboardSocket.instances.at(-1);
  await act(() => second.accept(dashboardUpdate('productivity', false, 3)));
  assert.equal(active(), 'Productivity');
  assert.deepEqual(status(), ['Ready', 'No priorities today.', 'Hardware: unavailable']);

  await act(() => {
    first.receive(dashboardUpdate('spotify', true, 8));
    second.receive(dashboardUpdate('spotify', true, 2), dashboardUpdate('spotify', true, 3));
    delayedTouch.resolve(navigationResponse('home'));
  });
  assert.equal(active(), 'Productivity');
  assert.deepEqual(status(), ['Ready', 'No priorities today.', 'Hardware: unavailable']);
  await act(() => second.receive(dashboardUpdate('device-settings', true, 4)));
  assert.equal(active(), 'Device Settings');
  assert.deepEqual(status(), ['Connected', 'Disconnected']);

  await act(async () => { t.mock.timers.tick(15_000); });
  assert.equal(first.sent.length, firstSendCount);
  assert.equal(second.sent.at(-1), '{"type":6}\u001e');
  await act(() => second.receive({ type: 6 }));
  await act(async () => { t.mock.timers.tick(15_000); });
  assert.equal(second.closed, undefined);
  await act(async () => { t.mock.timers.tick(15_000); });
  assert.ok(status().includes('Dashboard updates interrupted. Reconnecting…'));
  assert.equal(second.closed, true);
});

test('Live snapshots retry failed starts and recover after an extended outage', async (t) => {
  t.mock.timers.enable({ apis: ['Date', 'setTimeout'] });
  const { subscribeDashboardUpdates } = await vite.ssrLoadModule('/src/dashboardUpdates.ts');
  const delivered = [];
  let interruptions = 0;
  const dispose = subscribeDashboardUpdates(snapshot => delivered.push(snapshot.revision), () => interruptions++);
  t.after(dispose);
  const latest = () => DashboardSocket.instances.at(-1);
  const flush = () => new Promise(resolve => setImmediate(resolve));

  latest().disconnect();
  await flush();
  assert.equal(interruptions, 1);
  assert.deepEqual(delivered, []);
  t.mock.timers.tick(2_000);
  await latest().accept(dashboardUpdate('spotify', true, 50));
  assert.deepEqual(delivered, [50]);

  latest().disconnect();
  await flush();
  // Stay offline for 44 seconds, beyond the library's default reconnect schedule.
  for (let attempt = 0; attempt < 22; attempt++) {
    t.mock.timers.tick(2_000);
    latest().disconnect();
    await flush();
  }
  assert.equal(DashboardSocket.instances.length, 24);
  assert.equal(interruptions, 24);
  t.mock.timers.tick(2_000);
  await latest().accept(dashboardUpdate('home', true, 0), dashboardUpdate('spotify', true, 0));
  latest().receive(dashboardUpdate('spotify', true, 1), dashboardUpdate('home', true, 1));
  assert.deepEqual(delivered, [50, 0, 1]);

  latest().disconnect();
  await flush();
  dispose();
  t.mock.timers.tick(60_000);
  assert.equal(DashboardSocket.instances.length, 25);
  assert.equal(interruptions, 25);
});

test('Disposing a starting live subscription ignores late snapshots and stops retries', async (t) => {
  t.mock.timers.enable({ apis: ['Date', 'setTimeout'] });
  const { subscribeDashboardUpdates } = await vite.ssrLoadModule('/src/dashboardUpdates.ts');
  const received = t.mock.fn();
  const interrupted = t.mock.fn();
  const dispose = subscribeDashboardUpdates(received, interrupted);
  const [socket] = DashboardSocket.instances;
  socket.open();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(socket.sent[0], '{"protocol":"json","version":1}\u001e');

  dispose();
  socket.receive({}, dashboardUpdate('home', true, 0));
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(socket.closed, true);
  t.mock.timers.tick(60_000);
  assert.equal(DashboardSocket.instances.length, 1);
  assert.equal(received.mock.callCount(), 0);
  assert.equal(interrupted.mock.callCount(), 0);
});

test('App displays backend health from the relative API endpoint', async (t) => {
  const fetch = t.mock.method(globalThis, 'fetch', async url => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === '/api/navigation') return navigationResponse('home');
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === tasksPath) return Response.json([]);
    assert.equal(url, '/api/health');
    return Response.json({ status: 'healthy' });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  assert.equal(container.querySelector('main h1')?.textContent, 'Smart Desk Dashboard');
  assert.match(container.querySelector('.home__status').textContent, /Backend: healthy/);
  const healthRequests = fetch.mock.calls.filter(({ arguments: [url] }) => url === '/api/health');
  assert.equal(healthRequests.length, 1);
});

test('App shows five simulator buttons outside the preview and sends ordered edges', async (t) => {
  const capability = Promise.withResolvers();
  const firstPress = Promise.withResolvers();
  const inputs = [];
  let rejectInput = false;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === '/api/navigation') return navigationResponse('spotify');
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === mappingsPath) return Response.json(mappings);
    assert.equal(url, simulatorPath);
    if (options.method !== 'POST') return capability.promise;
    assert.equal(options.headers['Content-Type'], 'application/json');
    inputs.push(JSON.parse(options.body));
    if (inputs.length === 1) return firstPress.promise;
    if (rejectInput) return new Response(null, { status: 503 });
    return new Response(null, { status: 204 });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  await act(async () => { capability.resolve(new Response(null, { status: 204 })); });
  const panel = container.querySelector('.simulator');
  assert.equal(panel, container.querySelector('.dashboard--preview').nextElementSibling);
  const buttons = Array.from(panel.querySelectorAll('[aria-label="Pushbuttons"] button'));
  const click = button => act(async () => { button.click(); });
  assert.deepEqual(buttons.map(button => button.textContent), ['Button 1', 'Button 2', 'Button 3', 'Button 4', 'Button 5']);

  await click(buttons[0]);
  assert.deepEqual(inputs, [{ button: 1, edge: 'Pressed' }]);
  assert.ok(buttons.every(button => button.disabled));
  await act(async () => { firstPress.resolve(new Response(null, { status: 204 })); });
  for (const button of buttons.slice(1)) {
    await click(button);
  }
  assert.deepEqual(inputs, [1, 2, 3, 4, 5].flatMap(button =>
    ['Pressed', 'Released'].map(edge => ({ button, edge }))));

  rejectInput = true;
  await click(buttons[0]);
  assert.equal(inputs.length, 11);
  assert.equal(panel.querySelector('[role="status"]').textContent, 'Could not send simulated button input. Try again.');
  assert.ok(buttons.every(button => !button.disabled));
  rejectInput = false;
  await click(buttons[0]);
  assert.ok(!panel.querySelector('[role="status"]'));
});

test('App sends one encoder request per step or click and recovers after rejection', async (t) => {
  const capability = Promise.withResolvers();
  const inputs = [];
  let rejectInput = false;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === '/api/navigation') return navigationResponse('spotify');
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === mappingsPath) return Response.json(mappings);
    if (url === simulatorPath && options.method !== 'POST') return capability.promise;
    assert.equal(url, encoderPath);
    assert.equal(options.method, 'POST');
    assert.equal(options.headers['Content-Type'], 'application/json');
    inputs.push(JSON.parse(options.body));
    return new Response(null, { status: rejectInput ? 503 : 204 });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  assert.ok(!container.querySelector('[aria-label="Rotary encoder"]'));
  await act(async () => { capability.resolve(new Response(null, { status: 204 })); });
  const panel = container.querySelector('.simulator');
  const controls = Array.from(panel.querySelectorAll('[aria-label="Rotary encoder"] button'));
  assert.deepEqual(controls.map(button => button.textContent),
    ['Rotate clockwise', 'Rotate counter-clockwise', 'Press encoder']);
  for (const button of [...controls, controls[0]]) {
    await act(async () => { button.click(); });
  }
  assert.deepEqual(inputs, ['Clockwise', 'CounterClockwise', 'Click', 'Clockwise'].map(action => ({ action })));

  rejectInput = true;
  await act(async () => { controls[2].click(); });
  assert.equal(panel.querySelector('[role="status"]').textContent, 'Could not send simulated encoder input. Try again.');
  assert.ok(controls.every(button => !button.disabled));
  rejectInput = false;
  await act(async () => { controls[2].click(); });
  assert.ok(!panel.querySelector('[role="status"]'));
  assert.deepEqual(inputs.slice(4), [{ action: 'Click' }, { action: 'Click' }]);
});

test('Simulator indicators follow live RGB snapshots and recover after disconnect', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  const capability = Promise.withResolvers();
  const fetch = t.mock.method(globalThis, 'fetch', async url => {
    if (url === simulatorPath) return capability.promise;
    if (url === mappingsPath) return Response.json(mappings);
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === focusTimerPath) return Response.json(initialTimer);
    assert.equal(url, '/api/navigation');
    return navigationResponse('spotify');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  await act(async () => { capability.resolve(new Response(null, { status: 204 })); });
  const panel = container.querySelector('[aria-label="RGB output"]');
  const indicators = Array.from(panel.querySelectorAll('.simulator__led-state'));
  const text = () => indicators.map(node => node.lastElementChild.textContent);
  const swatches = () => indicators.map(node =>
    (node.firstElementChild.style.backgroundColor ?? '').replace(/\s+,/g, ','));
  const sockets = () => DashboardSocket.instances.filter(socket =>
    socket.url === 'ws://127.0.0.1:5173/api/simulator/leds/updates');
  const off = [0, 0, 0];
  const colors = [[255, 64, 0], [8, 200, 4], [20, 40, 255]];
  const rgb = colors.map(channels => `rgb(${channels.join(', ')})`);
  function ledUpdate(revision, ...values) {
    const leds = values.map(([red, green, blue], index) => ({ led: index + 1, color: { red, green, blue } }));
    return { type: 1, target: 'LedOutput', arguments: [{ revision, leds, overriddenLeds: [] }] };
  }

  assert.deepEqual(indicators.map(node => node.children[1].textContent), ['LED 1', 'LED 2', 'LED 3']);
  assert.deepEqual(text(), Array(3).fill('Waiting for output'));
  assert.equal(sockets().length, 1);
  const [first] = sockets();
  await act(() => first.accept(ledUpdate(0, off, off, off)));
  assert.deepEqual(text(), Array(3).fill('Off'));
  const dashboard = DashboardSocket.instances.find(socket => socket.url.endsWith('/api/dashboard/updates'));
  await act(() => dashboard.accept(dashboardUpdate('spotify', true, 1)));
  const fetchCount = fetch.mock.callCount();
  await act(() => first.receive(ledUpdate(1, colors[0], off, off)));
  assert.deepEqual(text(), [rgb[0], 'Off', 'Off']);
  await act(() => first.receive(ledUpdate(2, colors[0], colors[1], off), ledUpdate(3, ...colors)));
  assert.deepEqual(text(), rgb);
  assert.deepEqual(swatches(), rgb);
  await act(() => first.receive(ledUpdate(4, colors[0], off, colors[2])));
  assert.deepEqual(text(), [rgb[0], 'Off', rgb[2]]);
  assert.deepEqual(swatches(), [rgb[0], '', rgb[2]]);
  const paused = [255, 160, 0];
  await act(() => first.receive(ledUpdate(5, colors[0], off, paused)));
  await act(() => dashboard.receive(dashboardUpdate('spotify', false, 2)));
  assert.match(panel.querySelector('[role="status"]').textContent, /Hardware unavailable.*last applied/);
  assert.deepEqual(text(), [rgb[0], 'Off', 'rgb(255, 160, 0)']);
  await act(() => {
    dashboard.receive(dashboardUpdate('spotify', true, 3));
    first.receive(ledUpdate(6, off, off, off));
  });
  assert.ok(!panel.querySelector('[role="status"]'));
  assert.deepEqual(text(), Array(3).fill('Off'));

  await act(() => first.disconnect());
  assert.match(panel.querySelector('[role="status"]').textContent, /Reconnecting/);
  await act(() => t.mock.timers.tick(2_000));
  assert.equal(sockets().length, 2);
  const second = sockets().at(-1);
  await act(() => second.accept(ledUpdate(8, colors[2], off, colors[0]), ledUpdate(7, off, off, off)));
  await act(() => first.receive(ledUpdate(9, off, off, off)));
  assert.deepEqual(text(), [rgb[2], 'Off', rgb[0]]);
  assert.deepEqual(swatches(), [rgb[2], '', rgb[0]]);
  assert.ok(!panel.querySelector('[role="status"]'));
  assert.equal(fetch.mock.callCount(), fetchCount);
});

test('RGB diagnostics send backend commands and display only applied output', async (t) => {
  const requests = [];
  let responseStatus = 204;
  t.mock.method(globalThis, 'fetch', async (path, { method, body }) => {
    requests.push([path, method, body && JSON.parse(body)]);
    return new Response(null, { status: responseStatus });
  });
  const { SimulatorLeds } = await vite.ssrLoadModule('/src/SimulatorLeds.tsx');
  const panel = await render(t, () => createElement(SimulatorLeds, { isHardwareAvailable: true }));
  const button = label => Array.from(panel.querySelectorAll('button')).find(button => button.textContent.trim() === label);
  const click = label => act(async () => button(label).click());
  const socket = DashboardSocket.instances[0];
  const current = panel.querySelectorAll('.simulator__led-state')[1];
  const off = { red: 0, green: 0, blue: 0 };
  const color = { red: 18, green: 52, blue: 86 };
  function update(revision, color, overriddenLeds) {
    return { type: 1, target: 'LedOutput', arguments: [{
      revision, overriddenLeds, leds: [{ led: 1, color: off }, { led: 2, color }, { led: 3, color: off }],
    }] };
  }

  assert.equal(button('Set LED 2').disabled, true);
  await act(() => socket.accept(update(0, off, [])));
  panel.querySelector('[aria-label="LED 2 colour"]').value = '#123456';
  await click('Set LED 2');
  assert.equal(current.lastElementChild.textContent, 'Off');
  await act(() => socket.receive(update(1, color, [2])));
  assert.equal(current.children[1].textContent, 'LED 2 · Override');
  assert.equal(current.lastElementChild.textContent, 'rgb(18, 52, 86)');

  responseStatus = 503;
  await click('Turn LED 2 off');
  assert.match(panel.querySelector('[role="status"]').textContent, /Could not apply/);
  assert.equal(current.lastElementChild.textContent, 'rgb(18, 52, 86)');

  responseStatus = 204;
  await click('Turn all LEDs off');
  await act(() => socket.receive(update(2, off, [1, 2, 3])));
  assert.equal(current.lastElementChild.textContent, 'Off');
  await click('Restore application lighting');
  await act(() => socket.receive(update(3, off, [])));
  assert.equal(current.children[1].textContent, 'LED 2');
  assert.equal(button('Restore application lighting').disabled, true);
  assert.deepEqual(requests, [
    ['/api/simulator/leds/2', 'PUT', color],
    ['/api/simulator/leds/2', 'PUT', off],
    ['/api/simulator/leds/all-off', 'PUT', undefined],
    ['/api/simulator/leds/overrides', 'DELETE', undefined],
  ]);
});

test('Hardware updates refresh Spotify without interrupting or repeating a touch action', async (t) => {
  const pendingTouch = Promise.withResolvers();
  let playback = initialPlayback;
  const requests = [];
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === '/api/navigation') return navigationResponse('spotify');
    requests.push(url);
    if (url === playbackPath) return Response.json(playback);
    assert.equal(url, playbackPath + '/play');
    return pendingTouch.promise;
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const socket = DashboardSocket.instances.find(entry => entry.url.endsWith('/api/dashboard/updates'));
  await act(() => socket.accept(dashboardUpdate('spotify', true, 1, 0)));
  requests.length = 0;

  const play = container.querySelector('[aria-label="Playback controls"]').children[1];
  await act(() => play.click());
  playback = { ...initialPlayback, volume: 55, isPlaying: true };
  await act(() => socket.receive(dashboardUpdate('spotify', true, 2, 1)));
  assert.deepEqual(requests, [playbackPath + '/play']);
  await act(async () => { pendingTouch.resolve(Response.json({ ...initialPlayback, isPlaying: true })); });
  assert.deepEqual(requests, [playbackPath + '/play', playbackPath]);
  assert.match(container.querySelector('main').textContent, /Volume 55%/);
});

test('Simulator shows current mappings and recent events while touch works through hardware disconnection', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  const capability = Promise.withResolvers();
  const requests = [];
  let rejectAvailability = true;
  let activePage = 'spotify';
  let timer = initialTimer;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return capability.promise;
    if (url === mappingsPath) {
      const contextual = activePage === 'spotify'
        ? [{ button: 4, action: 'Previous track' }, { encoder: 'Clockwise', action: 'Raise volume' }]
        : [{ encoder: 'Clockwise', action: 'Add one minute' }, { encoder: 'Press', action: 'Start / pause / resume' }];
      return Response.json([...mappings, ...contextual]);
    }
    if (url === playbackPath) return Response.json(initialPlayback);
    if (url === tasksPath) return Response.json([]);
    if (url === focusTimerPath) return Response.json(timer);
    if (url === '/api/navigation' && options.method !== 'PUT') return navigationResponse('spotify');
    assert.equal(options.method, 'PUT');
    const body = JSON.parse(options.body);
    requests.push([url, body]);
    if (url === '/api/navigation') {
      activePage = body.pageId;
      return navigationResponse(activePage);
    }
    assert.equal(url, '/api/simulator/availability');
    return new Response(null, { status: rejectAvailability ? 503 : 204 });
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  await act(async () => { capability.resolve(new Response(null, { status: 204 })); });
  const panel = container.querySelector('.simulator');
  const socket = path => DashboardSocket.instances.findLast(entry => entry.url.endsWith(path));
  const dashboard = socket('/api/dashboard/updates');
  const diagnosticsPath = '/api/diagnostics/hardware-events';
  const diagnostics = socket(diagnosticsPath);
  const history = (revision, ...events) => ({ type: 1, target: 'HardwareHistory', arguments: [{ revision, events }] });
  const connect = { kind: 'availability', isAvailable: true };
  const disconnect = { kind: 'availability', isAvailable: false };
  const rotate = { kind: 'encoderRotation', direction: 'CounterClockwise' };
  const descriptions = label => Array.from(panel.querySelectorAll(`[aria-label="${label}"] li`), node => node.textContent);
  const availability = () => Array.from(panel.querySelectorAll('button')).find(button => /simulated hardware|hardware status/.test(button.textContent));

  assert.equal(availability().disabled, true);
  await act(() => Promise.all([
    dashboard.accept(dashboardUpdate('spotify', true, 1)),
    diagnostics.accept(history(2, connect, rotate)),
  ]));
  assert.match(panel.textContent, /Active page · Spotify/);
  assert.deepEqual(descriptions('Effective control mappings'),
    ['Button 1 · Home', 'Button 2 · Next', 'Button 3 · Previous', 'Button 4 · Previous track', 'Encoder clockwise · Raise volume']);
  assert.deepEqual(descriptions('Recent hardware events'), ['Encoder · Counter-clockwise', 'Hardware connected']);
  assert.equal(availability().textContent, 'Disconnect simulated hardware');
  await act(async () => { availability().click(); });
  assert.match(panel.textContent, /Could not change simulated hardware availability/);

  rejectAvailability = false;
  await act(async () => { availability().click(); });
  await act(() => {
    dashboard.receive(dashboardUpdate('spotify', false, 2));
    diagnostics.receive(history(3, rotate, disconnect));
  });
  assert.equal(availability().textContent, 'Reconnect simulated hardware');
  assert.deepEqual(descriptions('Recent hardware events'), ['Hardware disconnected', 'Encoder · Counter-clockwise']);
  assert.match(container.querySelector('main').textContent, /Hardware: unavailable/);

  const productivity = Array.from(container.querySelectorAll('nav button')).find(button => button.textContent === 'Productivity');
  assert.equal(productivity.disabled, false);
  await act(async () => { productivity.click(); });
  await act(() => dashboard.receive(dashboardUpdate('productivity', false, 3)));
  assert.equal(container.querySelector('main h1').textContent, 'Focus');
  assert.match(panel.textContent, /Active page · Productivity/);
  assert.deepEqual(descriptions('Effective control mappings'), [
    'Button 1 · Home', 'Button 2 · Next', 'Button 3 · Previous', 'Encoder clockwise · Add one minute',
    'Press encoder · Start / pause / resume',
  ]);

  await act(() => diagnostics.disconnect());
  assert.match(panel.textContent, /Hardware event updates interrupted/);
  await act(async () => { availability().click(); });
  await act(() => dashboard.receive(dashboardUpdate('productivity', true, 4)));
  timer = { ...initialTimer, durationSeconds: 1560, remainingMs: 1_560_000 };
  await act(() => dashboard.receive(dashboardUpdate('productivity', true, 5, 1)));
  assert.equal(container.querySelector('[role="timer"]').textContent, '26:00');
  await act(() => t.mock.timers.tick(2_000));
  await act(() => socket(diagnosticsPath).accept(history(4, disconnect, connect), history(3, rotate, disconnect)));
  assert.deepEqual(descriptions('Recent hardware events'), ['Hardware connected', 'Hardware disconnected']);
  assert.doesNotMatch(panel.textContent, /Hardware event updates interrupted/);
  assert.match(container.querySelector('main').textContent, /Hardware: available/);
  assert.deepEqual(requests, [
    ['/api/simulator/availability', { isAvailable: false }],
    ['/api/simulator/availability', { isAvailable: false }],
    ['/api/navigation', { pageId: 'productivity' }],
    ['/api/simulator/availability', { isAvailable: true }],
  ]);
});

test('App omits the simulator panel when the Production host returns 404', async (t) => {
  const fetch = t.mock.method(globalThis, 'fetch', async url => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === playbackPath) return Response.json(initialPlayback);
    assert.equal(url, '/api/navigation');
    return navigationResponse('spotify');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  assert.ok(fetch.mock.calls.some(({ arguments: [url] }) => url === simulatorPath));
  assert.ok(!container.querySelector('.simulator'));
  assert.ok(!container.querySelector('[aria-label="Rotary encoder"]'));
  assert.ok(!container.querySelector('[aria-label="RGB output"]'));
  assert.deepEqual(DashboardSocket.instances.map(socket => socket.url),
    ['ws://127.0.0.1:5173/api/dashboard/updates']);
  assert.equal(container.querySelector('main h1').textContent, 'Spotify');
});

test('HomePage reports unavailable backend health when fetch fails', async (t) => {
  t.mock.method(globalThis, 'fetch', async () => {
    throw new TypeError('Network error');
  });
  const { HomePage } = await vite.ssrLoadModule('/src/HomePage.tsx');
  const container = await render(t, () => createElement(HomePage, { pages: [] }));
  assert.equal(container.querySelector('[role="status"]')?.textContent, 'Backend health unavailable.');
});

test('HomePage displays loading during a health check and recovers after a retry', async (t) => {
  const firstRequest = Promise.withResolvers();
  const retryRequest = Promise.withResolvers();
  const fetch = t.mock.method(globalThis, 'fetch', () => retryRequest.promise);
  fetch.mock.mockImplementationOnce(() => firstRequest.promise);
  const { HomePage } = await vite.ssrLoadModule('/src/HomePage.tsx');
  const container = await render(t, () => createElement(HomePage, { pages: [] }));
  const message = () => container.querySelector('[role="status"]')?.textContent;

  assert.equal(message(), 'Checking backend health…');
  assert.equal(container.querySelectorAll('button').length, 0);

  await act(() => firstRequest.reject(new TypeError('Network error')));
  assert.equal(message(), 'Backend health unavailable.');
  const retry = container.querySelector('button');
  assert.equal(retry?.textContent, 'Retry');

  await act(() => retry.click());
  assert.equal(message(), 'Checking backend health…');
  assert.equal(container.querySelectorAll('button').length, 0);

  await act(() => retryRequest.resolve(Response.json({ status: 'healthy' })));
  assert.equal(message(), 'Backend: healthy');
  assert.deepEqual(fetch.mock.calls.map(({ arguments: [url] }) => url),
    ['/api/health', '/api/health']);
});

test('EmptyState displays an empty result message', async (t) => {
  const { EmptyState } = await vite.ssrLoadModule('/src/DashboardStates.tsx');
  const container = await render(t, () => createElement(EmptyState, { message: 'No items available.' }));
  assert.equal(container.querySelector('[role="status"]')?.textContent, 'No items available.');
  assert.equal(container.querySelectorAll('button').length, 0);
});

const healthFailures = [
  ['a rejected fetch', 'network', async () => { throw new TypeError('Network error'); }],
  ['an HTTP failure', 'http', async () => new Response(null, { status: 503 })],
  ['malformed JSON', 'invalid-response', async () => new Response('<html>')],
  ['an unexpected JSON body', 'invalid-response', async () => Response.json({ status: 'unknown' })],
];

for (const [scenario, kind, fetch] of healthFailures) {
  test(`getHealth returns a defined error for ${scenario}`, async (t) => {
    const { ApiError, getHealth } = await vite.ssrLoadModule('/src/api.ts');
    t.mock.method(globalThis, 'fetch', fetch);
    await assert.rejects(getHealth(), { constructor: ApiError, kind });
  });
}

function StatusFixture() {
  const [status, setStatus] = useState('Unchecked');

  async function checkStatus() {
    const response = await fetch('/test/status');
    const data = await response.json();
    setStatus(data.status);
  }

  return createElement('div', null,
    createElement('button', { onClick: checkStatus }, 'Check status'),
    createElement('output', null, status),
  );
}

test('clicking the fixture button displays the mocked response', async (t) => {
  const fetch = t.mock.method(globalThis, 'fetch', async () =>
    Response.json({ status: 'Available' }));
  const container = await render(t, StatusFixture);
  const button = container.querySelector('button');
  const status = container.querySelector('output');

  assert.equal(status.textContent, 'Unchecked');
  assert.equal(fetch.mock.callCount(), 0);

  await act(() => button.click());

  assert.equal(status.textContent, 'Available');
  assert.deepEqual(fetch.mock.calls.map(({ arguments: args }) => args), [['/test/status']]);
});

test('Spotify refreshes read-only playback and Home from playback revisions', async (t) => {
  let playback = {
    ...initialPlayback, isReadOnly: true, volume: null,
    track: { ...trackWithArtwork, title: 'Fixture track', spotifyUrl: 'https://open.spotify.com/track/FixtureTrack0000000001' },
  };
  let playbackReads = 0;
  let failure;
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === simulatorPath) return new Response(null, { status: 404 });
    if (url === '/api/navigation') return navigationResponse('home');
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    if (url === tasksPath) return Response.json([]);
    assert.equal(url, playbackPath);
    assert.equal(options.method, undefined);
    playbackReads++;
    return failure ? playbackProblem(...failure) : playback ? Response.json(playback) : new Response(null, { status: 503 });
  });

  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  const socket = DashboardSocket.instances.find(entry => entry.url.endsWith('/api/dashboard/updates'));
  function update(page, revision, playbackRevision) {
    const message = dashboardUpdate(page, true, revision, 0);
    message.arguments[0].playbackRevision = playbackRevision;
    return message;
  }
  await act(() => socket.accept(update('home', 1, 1)));
  const main = container.querySelector('main');
  assert.match(main.textContent, /Fixture track/);

  playback = { ...playback, track: { ...playback.track, title: 'Changed fixture', artworkUrl: null } };
  await act(() => socket.receive(update('home', 2, 2)));
  assert.match(main.textContent, /Changed fixture/);
  await act(() => socket.receive(update('spotify', 3, 2)));
  assert.equal(main.querySelector('h2 a').getAttribute('href'), playback.track.spotifyUrl);
  assert.match(main.textContent, /Artwork unavailable/);
  assert.equal(main.querySelectorAll('[aria-label="Playback controls"]').length, 0);

  const readsBefore = playbackReads;
  await act(() => socket.receive(update('spotify', 4, 2)));
  assert.equal(playbackReads, readsBefore);
  playback = null;
  await act(() => socket.receive(update('spotify', 5, 3)));
  assert.match(main.textContent, /Playback unavailable/);
  assert.doesNotMatch(main.textContent, /Changed fixture/);
  playback = { track: null, progressMs: 0, isPlaying: false, volume: null, device: null, isReadOnly: true };
  await act(() => socket.receive(update('spotify', 6, 4)));
  assert.match(main.textContent, /No track is playing/);

  playback = { ...initialPlayback, isSpotify: true, track: { ...trackWithArtwork, title: 'After skip' } };
  await act(() => socket.receive(update('home', 7, 5)));
  assert.match(main.textContent, /After skip/);
  failure = [429, 'rate-limited'];
  await act(() => socket.receive(update('home', 8, 6)));
  assert.match(main.textContent, /Spotify playback is rate limited/);
  assert.doesNotMatch(main.textContent, /After skip/);
  failure = [503, 'disconnected'];
  await act(() => socket.receive(update('home', 9, 7)));
  assert.match(main.textContent, /Spotify is disconnected/);
  failure = undefined;
  await act(() => socket.receive(update('spotify', 10, 8)));
  assert.match(main.textContent, /After skip/);
  assert.equal(main.querySelectorAll('[aria-label="Playback controls"]').length, 1);
});

function playbackProblem(status, code) {
  return Response.json({ type: `urn:smartdesk:playback:${code}`, detail: 'fixture-private-error' }, {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });
}

test('Spotify loads available devices and switches from idle playback', async (t) => {
  let deviceReads = 0;
  let playback = {
    ...initialPlayback, track: null, device: null, volume: null, isSpotify: true, isReadOnly: true,
  };
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    if (url === playbackPath) return Response.json(playback);
    if (url === playbackPath + '/devices') {
      deviceReads++;
      return Response.json([
        { id: 'fixture-speaker', name: 'Fixture speaker', isActive: false, isSelectable: true },
        { id: 'fixture-restricted', name: 'Restricted speaker', isActive: false, isSelectable: false },
      ]);
    }
    assert.equal(url, playbackPath + '/device');
    assert.equal(options.method, 'PUT');
    assert.deepEqual(JSON.parse(options.body), { deviceId: 'fixture-speaker' });
    playback = { ...playback, track: trackWithArtwork, device: 'Fixture speaker', volume: 35, isReadOnly: false };
    return Response.json(playback);
  });

  const container = await renderSpotify(t);
  const button = label => Array.from(container.querySelectorAll('button')).find(node => node.textContent === label);
  assert.match(container.textContent, /No track is playing/);
  assert.equal(deviceReads, 0);
  assert.equal(button('Playing').getAttribute('aria-selected'), 'true');
  await act(() => button('Devices').click());
  assert.equal(deviceReads, 1);
  assert.equal(button('Devices').getAttribute('aria-selected'), 'true');
  const chooser = container.querySelector('#playback-device');
  assert.equal(chooser.querySelector('option[value="fixture-restricted"]').disabled, true);
  assert.equal(button('Switch device').disabled, true);
  await act(() => {
    // Domino does not implement the live value setter on select elements.
    Object.defineProperty(chooser, 'value', { value: 'fixture-speaker', configurable: true });
    chooser.dispatchEvent(new window.Event('change', { bubbles: true }));
    delete chooser.value;
  });
  await act(() => button('Switch device').click());
  assert.equal(button('Playing').getAttribute('aria-selected'), 'true');
  assert.match(container.textContent, /Paused · Fixture speaker/);
  assert.match(container.textContent, /Volume 35%/);
  assert.equal(container.querySelectorAll('[aria-label="Volume controls"]').length, 0);
  assert.ok(!container.querySelector('#playback-device'));
  assert.equal(button('Play').disabled, false);
});

test('Spotify shows distinct action failures and Retry reads without repeating a mutation', async (t) => {
  const cases = [
    [503, 'disconnected', /Spotify is disconnected/],
    [429, 'rate-limited', /Spotify playback is rate limited/],
    [422, 'unsupported', /This playback action is unsupported/],
    [504, 'timed-out', /Playback request timed out/],
  ];
  for (const [status, code, message] of cases) {
    await t.test(code, async t => {
      const requests = [];
      t.mock.method(globalThis, 'fetch', async (url, options) => {
        requests.push([url, options.method]);
        if (url === playbackPath) return Response.json({ ...initialPlayback, isSpotify: true, canChangeVolume: true });
        assert.equal(url, playbackPath + '/next');
        return playbackProblem(status, code);
      });
      const container = await renderSpotify(t, { strict: true });
      const click = label => act(() => Array.from(container.querySelectorAll('button'))
        .find(button => button.textContent === label).click());
      requests.length = 0;
      await click('Next');
      assert.match(container.textContent, message);
      assert.doesNotMatch(container.textContent, /fixture-private-error/);
      await click('Retry');
      assert.doesNotMatch(container.textContent, message);
      assert.deepEqual(requests, [[playbackPath + '/next', 'POST'], [playbackPath, undefined]]);
    });
  }
});

test('Calendar shows overlapping all-day and recurring events across Melbourne dates', async (t) => {
  const { CalendarPage, CalendarSummary } = await vite.ssrLoadModule('/src/CalendarPage.tsx');
  const workshop = {
    kind: 'allDay', id: 'workshop', title: 'Sample workshop', seriesId: null,
    startDate: '2026-10-03', endDateExclusive: '2026-10-05',
  };
  const checkIn = (day, offset, endOffset = offset) => ({
    kind: 'timed', id: `check-in-${day}`, title: 'Sample check-in', seriesId: 'check-in',
    start: `2026-10-${day}T01:45:00+${offset}:00`, end: `2026-10-${day}T03:15:00+${endOffset}:00`,
    eventTimeZone: 'Asia/Tokyo',
  });
  const midnight = {
    kind: 'timed', id: 'midnight', title: 'Sample midnight end', seriesId: null,
    start: '2026-10-04T23:30:00+11:00', end: '2026-10-05T00:00:00+11:00', eventTimeZone: 'Australia/Melbourne',
  };
  const transition = checkIn('04', 10, 11);
  const snapshot = {
    status: 'available', displayTimeZone: 'Australia/Melbourne',
    date: '2026-10-04', endDateExclusive: '2026-10-11',
    today: [workshop, transition, midnight], upcoming: [transition, midnight, checkIn('05', 11)],
  };
  const calendar = {
    status: 'ready', lastSuccess: { snapshot, readAt: new Date('2026-10-03T14:00:00Z') }, retry() {},
  };
  const container = await render(t, function CalendarFixture() {
    const [subview, onSelectSubview] = useState('day');
    const [selectedDate, setDate] = useState();
    return createElement('main', null,
      createElement(CalendarSummary, { calendar }),
      createElement(CalendarPage, {
        calendar, subview, onSelectSubview, selectedDate,
        onSelectDate(date) { setDate(date); onSelectSubview('day'); },
      }));
  });

  const day = () => container.querySelector('[aria-label="Day agenda"]');
  assert.deepEqual(Array.from(day().querySelectorAll('strong')).map(item => item.textContent),
    ['Sample workshop', 'Sample check-in', 'Sample midnight end']);
  assert.match(day().textContent, /01:45.*03:15/);
  const summary = container.querySelector('[aria-label="Next event"]');
  assert.match(summary.textContent, /01:45.*Sample check-in/);

  await act(() => container.querySelectorAll('[role="tab"]')[1].click());
  const columns = container.querySelectorAll('[aria-label="Week overview"] section');
  assert.equal(columns.length, 7);
  const firstEvent = columns[0].querySelector('li');
  assert.equal(firstEvent.querySelector('strong').textContent, 'Sample workshop');
  assert.equal(firstEvent.querySelector('.calendar__event-time').textContent, 'All day');
  assert.deepEqual(Array.from(columns[1].querySelectorAll('strong')).map(item => item.textContent), ['Sample check-in']);
  await act(() => columns[1].querySelector('button').click());
  assert.deepEqual(Array.from(day().querySelectorAll('strong')).map(item => item.textContent), ['Sample check-in']);
  assert.equal(container.querySelector('[aria-selected="true"]').textContent, 'Day');
});

test('Calendar request validates the feed and does not expose invalid event data', async (t) => {
  const { getCalendar } = await vite.ssrLoadModule('/src/api.ts');
  const previousFetch = globalThis.fetch;
  t.after(() => { globalThis.fetch = previousFetch; });
  const snapshot = {
    status: 'empty', displayTimeZone: 'Australia/Melbourne',
    date: '2026-10-04', endDateExclusive: '2026-10-11', today: [], upcoming: [],
  };
  let response = snapshot;
  globalThis.fetch = async (path, options) => {
    assert.equal(path, '/api/calendar');
    assert.equal(options.cache, 'no-store');
    return Response.json(response);
  };
  const signal = new AbortController().signal;
  assert.deepEqual(await getCalendar(signal), snapshot);

  for (const invalid of [
    { displayTimeZone: 'Invalid/Zone' }, { date: '2026-09-34' },
    { upcoming: [{ kind: 'allDay', id: 'event', title: 'Synthetic private title', startDate: '2026-10-05' }] },
  ]) {
    response = { ...snapshot, ...invalid };
    await assert.rejects(getCalendar(signal), error =>
      error.kind === 'invalid-response' && error.message === 'The backend returned an invalid calendar response.');
  }
});

const weatherFixture = {
  status: 'available',
  location: { name: 'Sample Melbourne', timeZone: 'Australia/Melbourne' },
  lastUpdatedAt: '2026-12-27T22:35:00Z',
  forecast: {
    attribution: 'Synthetic weather fixture',
    current: { observedAt: '2026-12-28T09:35:00+11:00', temperatureCelsius: 24, conditions: 'Clear' },
    hourly: Array.from({ length: 7 }, (_, index) => ({
      time: `2026-12-28T${10 + index}:00:00+11:00`, temperatureCelsius: 24 + index,
      conditions: 'Clear', precipitationProbabilityPercent: 15 + index,
    })),
    daily: ['2026-12-28', '2026-12-29', '2026-12-30', '2026-12-31', '2027-01-01', '2027-01-02', '2027-01-03']
      .map((date, index) => ({
        date, highCelsius: 28 - index, lowCelsius: 17 - index,
        conditions: index === 1 ? 'Showers' : 'Clear', precipitationProbabilityPercent: index === 1 ? 70 : 20,
      })),
  },
};

test('Weather presents local current, hourly and daily forecasts with the original stale timestamp', async (t) => {
  const { WeatherPage, WeatherSummary } = await vite.ssrLoadModule('/src/WeatherPage.tsx');
  const weather = { status: 'stale', reading: weatherFixture, retry() {} };
  const container = await render(t, function WeatherFixture() {
    const [subview, onSelectSubview] = useState('today');
    return createElement('main', null,
      createElement(WeatherSummary, { weather }),
      createElement(WeatherPage, { weather, subview, onSelectSubview }));
  });

  const section = name => container.querySelector(`section[aria-label="${name}"]`);
  const summary = section('Weather summary');
  assert.match(summary.textContent, /24 °C · Sample Melbourne · Clear/);
  assert.match(summary.textContent, /Stale · Last updated/);
  assert.equal(summary.querySelector('time').dateTime, weatherFixture.lastUpdatedAt);
  assert.match(summary.textContent, /Synthetic weather fixture/);
  assert.match(section('Current conditions').textContent, /High 28° · Low 17°.*Rain today 20%/);
  const hourly = section('Hourly forecast').querySelectorAll('li');
  assert.equal(hourly.length, 6);
  assert.match(hourly[0].textContent, /10:00.*24°.*Rain 15%/);
  assert.equal(section('Extended forecast').querySelectorAll('li').length, 3);

  await act(() => container.querySelectorAll('[role="tab"]')[1].click());
  const daily = section('Daily forecast').querySelectorAll('li');
  assert.equal(daily.length, 7);
  assert.match(daily[1].textContent, /Showers · Rain 70%.*High 27° · Low 16°/);
  assert.equal(daily[6].querySelector('time').dateTime, '2027-01-03');
  assert.equal(container.querySelector('.weather__update time').dateTime, weatherFixture.lastUpdatedAt);
});

test('Weather validates forecasts and supports empty sections and unavailable results', async (t) => {
  const { getWeather } = await vite.ssrLoadModule('/src/api.ts');
  const previousFetch = globalThis.fetch;
  t.after(() => { globalThis.fetch = previousFetch; });

  let response = weatherFixture;
  globalThis.fetch = async (path, options) => {
    assert.equal(path, '/api/weather');
    assert.equal(options.cache, 'no-store');
    return Response.json(response);
  };
  const signal = new AbortController().signal;
  assert.deepEqual(await getWeather(signal), weatherFixture);
  response = { ...weatherFixture, status: 'stale' };
  assert.deepEqual(await getWeather(signal), response);
  response = { ...weatherFixture, forecast: { ...weatherFixture.forecast, current: null, hourly: [], daily: [] } };
  assert.deepEqual(await getWeather(signal), response);
  response = { status: 'unavailable', forecast: null, location: null, lastUpdatedAt: null };
  assert.deepEqual(await getWeather(signal), { status: 'unavailable' });

  for (const invalid of [
    { location: { name: 'Sample Melbourne', timeZone: 'Invalid/Zone' } },
    { lastUpdatedAt: '2026-12-27T22:35:00' },
    { forecast: { ...weatherFixture.forecast, hourly: [{ ...weatherFixture.forecast.hourly[0], precipitationProbabilityPercent: 101 }] } },
    { forecast: { ...weatherFixture.forecast, daily: [{ ...weatherFixture.forecast.daily[0], date: '2026-02-30' }] } },
  ]) {
    response = { ...weatherFixture, ...invalid };
    await assert.rejects(getWeather(signal), error => error.kind === 'invalid-response');
  }
});

test('Weather applies fresh encoder requests and remembers touch selection through page changes', async (t) => {
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  t.mock.method(globalThis, 'fetch', async url => {
    if (url === '/api/navigation') {
      return Response.json({ activePageId: 'weather', pages: [...pages, { id: 'weather', label: 'Weather' }] });
    }
    if (url === '/api/weather') return Response.json(weatherFixture);
    if (url === '/api/health') return Response.json({ status: 'healthy' });
    if (url === tasksPath) return Response.json([]);
    if (url === playbackPath) return Response.json(initialPlayback);
    return new Response(null, { status: 404 });
  });
  const container = await render(t, App);
  const socket = DashboardSocket.instances.find(entry => entry.url.endsWith('/api/dashboard/updates'));
  const selection = () => container.querySelector('[role="tab"][aria-selected="true"]').textContent;
  function update(activePageId, revision, section, requestRevision) {
    const message = dashboardUpdate(activePageId, true, revision);
    message.arguments[0].weatherSectionRequest = { section, revision: requestRevision };
    return message;
  }

  await act(() => socket.accept(update('weather', 3, 'week', 2)));
  assert.equal(selection(), 'Today');
  await act(() => socket.receive(update('weather', 4, 'week', 3)));
  assert.equal(selection(), 'Week');
  await act(() => container.querySelector('[role="tab"]').click());
  assert.equal(selection(), 'Today');
  await act(() => socket.receive(update('home', 5, 'week', 3)));
  await act(() => socket.receive(update('weather', 6, 'week', 3)));
  assert.equal(selection(), 'Today');
  await act(() => socket.receive(update('weather', 7, 'week', 4)));
  assert.equal(selection(), 'Week');
});

const emptyFitness = {
  status: 'empty', bodyweight: [], weeklyBodyweight: [], dailyNutrition: [], trainingSessions: [], weeklyTraining: [],
};
const fitnessFixture = {
  ...emptyFitness,
  status: 'available',
  bodyweight: [{ date: '2026-03-06', kilograms: 74 }, { date: '2026-03-09', kilograms: 72.5 }],
  weeklyBodyweight: [{ weekStart: '2026-03-09', averageKilograms: 72.5, readingCount: 1 }],
  dailyNutrition: [{ date: '2026-03-09', caloriesKcal: 1160, proteinGrams: 75, carbohydratesGrams: 128, fatGrams: 39, entryCount: 2 }],
  trainingSessions: [{ date: '2026-03-09', name: 'Fixture strength' }],
  weeklyTraining: [{ weekStart: '2026-03-09', sessionCount: 1 }],
};

test('Fitness views and Home use recorded weekly averages, dates, nutrition and training', async (t) => {
  const { FitnessPage, FitnessSummary } = await vite.ssrLoadModule('/src/FitnessPage.tsx');
  const fitness = { status: 'ready', reading: { snapshot: fitnessFixture }, retry() {} };
  const container = await render(t, function FitnessFixture() {
    const [subview, onSelectSubview] = useState('overview');
    return createElement('main', null,
      createElement(FitnessSummary, { fitness }),
      createElement(FitnessPage, { fitness, subview, onSelectSubview }));
  });

  const summary = container.querySelector('[aria-label="Fitness summary"]');
  assert.match(summary.textContent, /72\.5 kg weekly average.*1 recorded session.*Synthetic fitness data/);
  const active = () => container.querySelector('[role="tabpanel"]:not([hidden])');
  assert.match(active().textContent, /Weekly average72\.5 kg.*1 reading/);
  assert.match(active().querySelector('[role="img"]').getAttribute('aria-label'), /Bodyweight history in kg.*74 kg.*72\.5 kg/);
  assert.equal(active().querySelectorAll('.fitness__day').length, 7);
  assert.equal(active().querySelectorAll('.fitness__point').length, 2);

  await act(() => container.querySelectorAll('[role="tab"]')[1].click());
  assert.match(active().textContent, /1,160 kcal.*75 g.*Entries2.*Carbohydrates128 g.*Fat39 g/);
  assert.match(active().querySelector('[role="img"]').getAttribute('aria-label'), /Recorded energy in kcal.*1,160 kcal/);

  await act(() => container.querySelectorAll('[role="tab"]')[2].click());
  assert.match(active().textContent, /Fixture strength.*Latest recorded week1 session/);
  assert.equal(active().querySelector('time').dateTime, '2026-03-09');
});

test('Fitness validates responses and shows empty, invalid and partial records safely', async (t) => {
  const { useFitness } = await vite.ssrLoadModule('/src/useFitness.ts');
  const { FitnessPage } = await vite.ssrLoadModule('/src/FitnessPage.tsx');
  const { getFitness } = await vite.ssrLoadModule('/src/api.ts');
  let response = { ...fitnessFixture, issues: [] };
  const fetch = t.mock.method(globalThis, 'fetch', async () => Response.json(response));
  const signal = new AbortController().signal;
  assert.deepEqual(await getFitness(signal), fitnessFixture);
  assert.deepEqual(fetch.mock.calls[0].arguments, ['/api/fitness', { signal, cache: 'no-store' }]);
  for (const overrides of [
    { bodyweight: [{ date: '2026-02-30', kilograms: 74 }] },
    { dailyNutrition: [{ ...fitnessFixture.dailyNutrition[0], fatGrams: -1 }] },
    { weeklyBodyweight: [{ ...fitnessFixture.weeklyBodyweight[0], readingCount: 0 }] },
    { trainingSessions: [{ date: '2026-03-09', name: ' ' }] },
  ]) {
    response = { ...fitnessFixture, ...overrides };
    await assert.rejects(getFitness(signal), error => error.kind === 'invalid-response');
  }

  response = emptyFitness;
  let retry;
  const container = await render(t, function FitnessFixture() {
    const fitness = useFitness(true);
    retry = fitness.retry;
    return createElement(FitnessPage, { fitness, subview: 'overview' });
  });
  assert.match(container.textContent, /No fitness records/);

  response = { ...emptyFitness, status: 'invalid', issues: [{ dataset: 'Synthetic identifier' }] };
  await act(() => retry());
  assert.match(container.textContent, /Fitness fixture contains no valid records/);
  assert.doesNotMatch(container.textContent, /Synthetic identifier/);

  response = { ...emptyFitness, status: 'partial', trainingSessions: fitnessFixture.trainingSessions,
    weeklyTraining: fitnessFixture.weeklyTraining };
  await act(() => retry());
  assert.match(container.textContent, /Some fitness records are invalid.*No bodyweight.*Fixture strength/);
});

const investmentFixture = {
  status: 'available', source: 'synthetic', asOf: '2026-03-11T04:00:00Z',
  instruments: [
    {
      symbol: 'SYNTHETF', name: 'Synthetic Broad Market ETF', kind: 'etf', currency: 'AUD', marketStatus: 'open',
      quote: {
        price: 102.5, previousClose: 100, quotedAt: '2026-03-11T03:45:00Z',
        isDelayed: true, delayMinutes: 15, dailyChange: 2.5, dailyChangePercent: 2.5,
      },
      history: [{ date: '2026-03-05', close: 97.8 }, { date: '2026-03-06', close: null },
        { date: '2026-03-09', close: 100 }, { date: '2026-03-10', close: 101 }],
    },
    {
      symbol: 'SYNTHEQ', name: 'Synthetic Industries', kind: 'equity', currency: 'USD', marketStatus: 'closed',
      quote: {
        price: 48.75, previousClose: 50, quotedAt: '2026-03-10T20:00:00Z',
        isDelayed: false, delayMinutes: 0, dailyChange: -1.25, dailyChangePercent: -2.5,
      },
      history: [{ date: '2026-03-10', close: 0 }],
    },
  ],
};

test('Investments shows signed changes, timestamps, currency, delay and read-only detail', async (t) => {
  const { InvestmentsPage, InvestmentSummary } = await vite.ssrLoadModule('/src/InvestmentsPage.tsx');
  const investments = { status: 'ready', snapshot: investmentFixture, retry() {} };
  const container = await render(t, function InvestmentFixture() {
    const [subview, onSelectSubview] = useState('watchlist');
    const [selectedSymbol, selectInstrument] = useState();
    return createElement('main', null,
      createElement(InvestmentSummary, { investments }),
      createElement(InvestmentsPage, {
        investments, subview, onSelectSubview, selectedSymbol,
        onSelectInstrument(symbol) {
          selectInstrument(symbol);
          onSelectSubview('history');
        },
      }));
  });

  const active = () => container.querySelector('[role="tabpanel"]:not([hidden])');
  const [fund, equity] = Array.from(active().querySelectorAll('li'));
  assert.match(fund.textContent, /SYNTHETF.*AUD 102\.50.*AUD \+2\.50 \(\+2\.50%\).*Open.*Delayed 15 min.*UTC/);
  assert.match(equity.textContent, /SYNTHEQ.*USD 48\.75.*USD -1\.25 \(-2\.50%\).*Closed.*No simulated delay.*UTC/);
  assert.equal(fund.querySelector('time').dateTime, investmentFixture.instruments[0].quote.quotedAt);
  assert.equal(equity.querySelector('time').dateTime, investmentFixture.instruments[1].quote.quotedAt);
  assert.match(container.querySelector('[aria-label="Investment summary"]').textContent,
    /SYNTHETF.*AUD 102\.50.*\+2\.50% daily.*Synthetic market data/);
  const chart = active().querySelector('[role="img"]');
  assert.match(chart.getAttribute('aria-label'), /SYNTHETF closing price history in AUD.*missing/);
  assert.equal(chart.querySelectorAll('circle').length, 3);
  assert.equal(chart.querySelectorAll('line').length, 1);

  await act(() => equity.querySelector('button').click());
  assert.equal(container.querySelector('h1').textContent, 'SYNTHEQ');
  const detail = active().querySelector('[aria-label="Instrument detail"]');
  assert.match(detail.textContent, /Synthetic Industries.*CurrencyUSD.*Market statusClosed.*Quote time.*Feed delayNo simulated delay/);
  assert.match(active().querySelector('[role="img"]').getAttribute('aria-label'), /USD 0\.00/);
  assert.equal(active().querySelectorAll('button, input, select, a').length, 0);
});

test('Investments retains the original snapshot on failure and distinguishes empty and invalid configuration', async (t) => {
  const { InvestmentsPage } = await vite.ssrLoadModule('/src/InvestmentsPage.tsx');
  const { useInvestments } = await vite.ssrLoadModule('/src/useInvestments.ts');
  const { getInvestments } = await vite.ssrLoadModule('/src/api.ts');
  let response = investmentFixture;
  const fetch = t.mock.method(globalThis, 'fetch', async () => response
    ? Response.json(response) : Response.json({ detail: 'Synthetic backend detail' }, { status: 500 }));
  const signal = new AbortController().signal;
  assert.deepEqual(await getInvestments(signal), investmentFixture);
  assert.deepEqual(fetch.mock.calls[0].arguments, ['/api/investments', { signal, cache: 'no-store' }]);
  for (const overrides of [
    { source: 'live' },
    { asOf: '2026-03-11' },
    { instruments: [investmentFixture.instruments[0], investmentFixture.instruments[0]] },
    { instruments: [{ ...investmentFixture.instruments[0], history: [{ date: '2026-03-05', close: -1 }] }] },
  ]) {
    response = { ...investmentFixture, ...overrides };
    await assert.rejects(getInvestments(signal), error => error.kind === 'invalid-response');
  }

  response = investmentFixture;
  let retry;
  const refreshed = await render(t, function InvestmentFixture() {
    const investments = useInvestments(true);
    retry = investments.retry;
    return createElement(InvestmentsPage, { investments, subview: 'watchlist' });
  });
  response = null;
  await act(() => retry());
  assert.match(refreshed.textContent, /Could not load investments.*Stale market data.*SYNTHETF/);
  assert.equal(refreshed.querySelector('[role="status"] time').dateTime, investmentFixture.asOf);
  assert.doesNotMatch(refreshed.textContent, /Synthetic backend detail/);

  response = { ...investmentFixture, status: 'empty', instruments: [] };
  await act(() => retry());
  assert.match(refreshed.textContent, /investment watchlist is empty/);
  assert.doesNotMatch(refreshed.textContent, /SYNTHETF|Stale market data/);

  response = { ...response, status: 'invalidConfiguration' };
  await act(() => retry());
  assert.match(refreshed.textContent, /investment watchlist configuration is invalid/);
});
