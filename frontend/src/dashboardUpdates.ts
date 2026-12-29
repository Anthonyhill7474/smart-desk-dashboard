import { subscribeSnapshots } from './liveSnapshots';

type WeatherSectionRequest = { section: 'today' | 'week'; revision: number };

function isWeatherSectionRequest(value: unknown): value is WeatherSectionRequest {
  return typeof value === 'object' && value !== null
    && 'section' in value && (value.section === 'today' || value.section === 'week')
    && 'revision' in value && typeof value.revision === 'number'
    && Number.isSafeInteger(value.revision) && value.revision > 0;
}

export type DashboardSnapshot = {
  activePageId: string;
  isHardwareAvailable: boolean;
  revision: number;
  controlRevision?: number;
  playbackRevision?: number;
  calendarScrollSteps?: number;
  weatherSectionRequest?: WeatherSectionRequest | null;
};

function isSnapshot(value: unknown): value is DashboardSnapshot {
  return typeof value === 'object' && value !== null
    && 'activePageId' in value && typeof value.activePageId === 'string'
    && 'isHardwareAvailable' in value && typeof value.isHardwareAvailable === 'boolean'
    && 'revision' in value && typeof value.revision === 'number'
    && Number.isSafeInteger(value.revision) && value.revision >= 0
    && (!('controlRevision' in value) || (typeof value.controlRevision === 'number'
      && Number.isSafeInteger(value.controlRevision) && value.controlRevision >= 0))
    && (!('playbackRevision' in value) || (typeof value.playbackRevision === 'number'
      && Number.isSafeInteger(value.playbackRevision) && value.playbackRevision >= 0))
    && (!('calendarScrollSteps' in value) || (typeof value.calendarScrollSteps === 'number'
      && Number.isSafeInteger(value.calendarScrollSteps)))
    && (!('weatherSectionRequest' in value) || value.weatherSectionRequest === null
      || isWeatherSectionRequest(value.weatherSectionRequest));
}

export function subscribeDashboardUpdates(
  onSnapshot: (snapshot: DashboardSnapshot) => void,
  onInterrupted: () => void,
): () => void {
  return subscribeSnapshots('/api/dashboard/updates', 'DashboardState', isSnapshot, onSnapshot, onInterrupted);
}
