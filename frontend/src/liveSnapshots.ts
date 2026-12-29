import { HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr';

const retryDelayMs = 2_000;

export function subscribeSnapshots<T extends { revision: number }>(
  path: string,
  target: string,
  isSnapshot: (value: unknown) => value is T,
  onSnapshot: (snapshot: T) => void,
  onInterrupted: () => void,
): () => void {
  const connection = new HubConnectionBuilder()
    .withUrl(new URL(path, window.location.href).href, {
      transport: HttpTransportType.WebSockets,
      skipNegotiation: true,
    })
    .configureLogging(LogLevel.None)
    .build();
  let disposed = false;
  let retry: ReturnType<typeof setTimeout> | undefined;
  let revision = -1;

  function receive(snapshot: unknown) {
    if (!disposed && isSnapshot(snapshot) && snapshot.revision > revision) {
      revision = snapshot.revision;
      onSnapshot(snapshot);
    }
  }

  function retryAfterInterruption() {
    if (disposed || retry !== undefined) return;
    retry = setTimeout(start, retryDelayMs);
    onInterrupted();
  }

  function start() {
    retry = undefined;
    // OnConnectedAsync can deliver a snapshot before start() resolves, with a
    // lower revision if the backend restarted while the connection was down.
    revision = -1;
    void connection.start().catch(retryAfterInterruption);
  }

  connection.on(target, receive);
  connection.onclose(retryAfterInterruption);
  start();
  return () => {
    disposed = true;
    clearTimeout(retry);
    connection.off(target, receive);
    void connection.stop();
  };
}
