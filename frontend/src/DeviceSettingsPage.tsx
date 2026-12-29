import { useEffect, useState } from 'react';
import { getDeviceSettings, type DeviceSettingsSnapshot } from './api';
import { ErrorState, LoadingState } from './DashboardStates';
import { IntegrationStatusPanel } from './IntegrationStatusPanel';

type DeviceSettingsPageProps = {
  connection: 'connecting' | 'connected' | 'interrupted';
  isHardwareAvailable?: boolean;
  showHeading?: boolean;
};

type SettingsState = DeviceSettingsSnapshot | 'loading' | 'unavailable';

export function DeviceSettingsPage({ connection, isHardwareAvailable, showHeading = true }: DeviceSettingsPageProps) {
  const [settings, setSettings] = useState<SettingsState>('loading');
  const [attempt, setAttempt] = useState(0);
  const [timeZone] = useState(() => Intl.DateTimeFormat().resolvedOptions().timeZone);

  useEffect(() => {
    const controller = new AbortController();
    getDeviceSettings(controller.signal).then(snapshot => {
      if (!controller.signal.aborted) setSettings(snapshot);
    }, () => {
      if (!controller.signal.aborted) setSettings('unavailable');
    });

    return () => controller.abort();
  }, [connection, attempt]);

  const snapshot = typeof settings === 'object' ? settings : undefined;
  const hardwareAvailable = connection === 'interrupted' ? undefined
    : isHardwareAvailable ?? snapshot?.isHardwareAvailable;

  return (
    <section aria-labelledby="device-settings-heading">
      {showHeading && <h1 id="device-settings-heading">Device Settings</h1>}
      <dl className="device-settings">
        <dt>Hardware provider</dt>
        <dd>{snapshot ? (snapshot.hardwareProvider === 'simulated' ? 'Simulated' : 'Unavailable') : 'Unknown'}</dd>
        <dt id="hardware-connection-label">Hardware connection</dt>
        <dd>
          <span role="status" aria-labelledby="hardware-connection-label">
            {hardwareAvailable === undefined ? 'Unknown' : hardwareAvailable ? 'Connected' : 'Disconnected'}
          </span>
        </dd>
        <dt>Display timezone</dt>
        <dd>{timeZone}</dd>
      </dl>
      {settings === 'loading' && <LoadingState message="Loading device settings…" />}
      {settings === 'unavailable' && (
        <ErrorState message="Device settings unavailable." onRetry={() => {
          setSettings('loading');
          setAttempt(current => current + 1);
        }} />
      )}
      <IntegrationStatusPanel />
    </section>
  );
}
