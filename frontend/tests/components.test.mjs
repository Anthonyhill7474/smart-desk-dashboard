import assert from 'node:assert/strict';
import { test } from 'node:test';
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

test('App renders the dashboard heading', async (t) => {
  const vite = await createServer({
    server: { middlewareMode: true, ws: false, hmr: false, watch: null },
    optimizeDeps: { noDiscovery: true, include: [] },
  });
  t.after(() => vite.close());

  const { App } = await vite.ssrLoadModule('/src/App.tsx');
  const container = await render(t, App);
  assert.equal(container.querySelector('main h1')?.textContent, 'Smart Desk Dashboard');
});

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
