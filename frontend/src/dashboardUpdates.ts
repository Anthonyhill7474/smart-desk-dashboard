export type DashboardSnapshot = {
  activePageId: string;
  isHardwareAvailable: boolean;
  revision: number;
};

const recordSeparator = '\u001e';
const ping = '{"type":6}' + recordSeparator;
const handshake = '{"protocol":"json","version":1}' + recordSeparator;

function isSnapshot(value: unknown): value is DashboardSnapshot {
  return typeof value === 'object' && value !== null
    && 'activePageId' in value && typeof value.activePageId === 'string'
    && 'isHardwareAvailable' in value && typeof value.isHardwareAvailable === 'boolean'
    && 'revision' in value && typeof value.revision === 'number'
    && Number.isSafeInteger(value.revision) && value.revision >= 0;
}

export function subscribeDashboardUpdates(
  onSnapshot: (snapshot: DashboardSnapshot) => void,
  onInterrupted: () => void,
): () => void {
  const url = new URL('/api/dashboard/updates', window.location.href);
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  let retry: ReturnType<typeof setTimeout>;
  let disposeConnection: () => void;

  function connect() {
    // This hub only sends JSON invocations. Use WebSockets directly, as the backend tests do.
    const socket = new WebSocket(url);
    let awaitingHandshake = true;
    // The backend can restart between connections, resetting its revision.
    let revision = -1;
    let timeout: ReturnType<typeof setTimeout>;
    let keepAlive: ReturnType<typeof setInterval>;

    function resetTimeout() {
      clearTimeout(timeout);
      timeout = setTimeout(interrupt, 30_000);
    }

    function interrupt() {
      disposeConnection();
      onInterrupted();
      retry = setTimeout(connect, 2_000);
    }

    disposeConnection = () => {
      clearTimeout(timeout);
      clearInterval(keepAlive);
      socket.onopen = socket.onmessage = socket.onerror = socket.onclose = null;
      socket.close();
    };
    resetTimeout();
    socket.onopen = () => {
      socket.send(handshake);
      keepAlive = setInterval(() => socket.send(ping), 15_000);
    };
    socket.onmessage = ({ data }) => {
      try {
        if (typeof data !== 'string' || !data.endsWith(recordSeparator)) {
          interrupt();
          return;
        }
        for (const frame of data.slice(0, -1).split(recordSeparator)) {
          const message = JSON.parse(frame);
          if (awaitingHandshake) {
            if (message.error) {
              interrupt();
              return;
            }
            awaitingHandshake = false;
          } else if (message.type === 7) {
            interrupt();
            return;
          } else if (message.type === 1 && message.target === 'DashboardState') {
            const snapshot: unknown = message.arguments?.[0];
            if (isSnapshot(snapshot) && snapshot.revision > revision) {
              revision = snapshot.revision;
              onSnapshot(snapshot);
            }
          }
        }
        resetTimeout();
      } catch {
        interrupt();
      }
    };
    socket.onerror = socket.onclose = interrupt;
  }

  connect();
  return () => {
    clearTimeout(retry);
    disposeConnection();
  };
}
