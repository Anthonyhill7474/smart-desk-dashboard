import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { createWindow } from 'domino';
import { act, createElement, useState } from 'react';
import { createServer } from 'vite';

const window = createWindow();
const { document } = window;
Object.assign(globalThis, { window, document, IS_REACT_ACT_ENVIRONMENT: true });

const { createRoot } = await import('react-dom/client');

async function render(t, component) {
  const container = document.createElement('div');
  document.body.appendChild(container);
  const root = createRoot(container);
  t.after(async () => {
    await act(() => root.unmount());
    document.body.removeChild(container);
  });
  await act(() => root.render(createElement(component)));
  return container;
}

const vite = await createServer({
  server: { middlewareMode: true, ws: false, hmr: false, watch: null },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());

test('DashboardShell puts navigation beside a focusable page region in the development preview', async (t) => {
  const { DashboardShell } = await vite.ssrLoadModule('/src/DashboardShell.tsx');
  const container = await render(t, () => createElement(DashboardShell, null,
    createElement('h1', null, 'Page content')));
  const preview = container.querySelector('.dashboard--preview');
  const home = preview.querySelector('nav[aria-label="Dashboard"] a');
  const page = preview.querySelector('main');

  assert.equal(home.textContent, 'Home');
  assert.equal(home.getAttribute('aria-current'), 'page');
  assert.equal(home.getAttribute('href'), `#${page.id}`);
  assert.equal(page.getAttribute('tabindex'), '-1');
  assert.equal(page.querySelector('h1').textContent, 'Page content');
});

test('App displays backend health from the relative API endpoint', async (t) => {
  const fetch = t.mock.method(globalThis, 'fetch', async () =>
    Response.json({ status: 'healthy' }));
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  assert.equal(container.querySelector('main h1')?.textContent, 'Smart Desk Dashboard');
  assert.equal(container.querySelector('[role="status"]')?.textContent, 'Backend: healthy');
  assert.deepEqual(fetch.mock.calls.map(({ arguments: [url] }) => url), ['/api/health']);
});

test('App reports unavailable backend health when fetch fails', async (t) => {
  t.mock.method(globalThis, 'fetch', async () => {
    throw new TypeError('Network error');
  });
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  assert.equal(container.querySelector('[role="status"]')?.textContent, 'Backend health unavailable.');
});

test('App displays loading during a health check and recovers after a retry', async (t) => {
  const firstRequest = Promise.withResolvers();
  const retryRequest = Promise.withResolvers();
  const fetch = t.mock.method(globalThis, 'fetch', () => retryRequest.promise);
  fetch.mock.mockImplementationOnce(() => firstRequest.promise);
  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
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
