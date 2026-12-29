import { subscribeSnapshots } from './liveSnapshots';

export type DashboardSnapshot = {
  activePageId: string;
  isHardwareAvailable: boolean;
  revision: number;
  controlRevision?: number;
  playbackRevision?: number;
  calendarScrollSteps?: number;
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
      && Number.isSafeInteger(value.calendarScrollSteps)));
}

export function subscribeDashboardUpdates(
  onSnapshot: (snapshot: DashboardSnapshot) => void,
  onInterrupted: () => void,
): () => void {
  return subscribeSnapshots('/api/dashboard/updates', 'DashboardState', isSnapshot, onSnapshot, onInterrupted);
}
