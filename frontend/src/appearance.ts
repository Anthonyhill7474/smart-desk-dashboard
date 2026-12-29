export type DashboardPalette = 'paper' | 'carbon' | 'midnight';
export type AppearanceSchedule = (now: Date) => DashboardPalette;
export type AppearancePreferences = {
  mode: 'automatic' | 'fixed';
  fixedPalette: DashboardPalette;
  dayPalette: DashboardPalette;
  dayStart: string;
  nightPalette: DashboardPalette;
  nightStart: string;
};

const defaultTimeZone = 'Australia/Melbourne';
const defaultAppearance: AppearancePreferences = {
  mode: 'automatic',
  fixedPalette: 'carbon',
  dayPalette: 'paper',
  dayStart: '07:00',
  nightPalette: 'carbon',
  nightStart: '21:00',
};

function isPalette(value: unknown): value is DashboardPalette {
  return value === 'paper' || value === 'carbon' || value === 'midnight';
}

function isStartTime(value: unknown): value is string {
  return typeof value === 'string' && value.length === 5 && /^(?:[01]\d|2[0-3]):[0-5]\d$/.test(value);
}

function startMinute(value: string): number {
  return Number(value.slice(0, 2)) * 60 + Number(value.slice(3));
}

export function appearanceTimeError(dayStart: unknown, nightStart: unknown): string | undefined {
  if (!isStartTime(dayStart) || !isStartTime(nightStart)) return 'Enter both start times.';
  if (dayStart === nightStart) return 'Choose different start times, or use fixed mode.';
}

export function readAppearancePreferences(body: unknown, allowDefaults = true) {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) return undefined;
  if (!allowDefaults && (!('timeZone' in body) || !('appearance' in body))) return undefined;
  const timeZone = 'timeZone' in body ? body.timeZone : defaultTimeZone;
  const appearance = 'appearance' in body ? body.appearance : defaultAppearance;
  if (typeof timeZone !== 'string' || !/^[A-Za-z]/.test(timeZone)
    || typeof appearance !== 'object' || appearance === null
    || !('mode' in appearance) || (appearance.mode !== 'automatic' && appearance.mode !== 'fixed')
    || !('fixedPalette' in appearance) || !isPalette(appearance.fixedPalette)
    || !('dayPalette' in appearance) || !isPalette(appearance.dayPalette)
    || !('nightPalette' in appearance) || !isPalette(appearance.nightPalette)
    || !('dayStart' in appearance) || !isStartTime(appearance.dayStart)
    || !('nightStart' in appearance) || !isStartTime(appearance.nightStart)
    || appearance.dayStart === appearance.nightStart) return undefined;

  const { mode, fixedPalette, dayPalette, nightPalette, dayStart, nightStart } = appearance;
  let localTime: Intl.DateTimeFormat;
  try {
    localTime = new Intl.DateTimeFormat('en-GB', { timeZone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
  } catch (error) {
    if (error instanceof RangeError) return undefined;
    throw error;
  }
  const preferences: AppearancePreferences = { mode, fixedPalette, dayPalette, dayStart, nightPalette, nightStart };
  const schedule: AppearanceSchedule = mode === 'fixed' ? () => fixedPalette
    : automaticSchedule(localTime, preferences);
  return { timeZone, appearance: preferences, schedule };
}

function automaticSchedule(localTime: Intl.DateTimeFormat, preferences: AppearancePreferences): AppearanceSchedule {
  const dayStart = startMinute(preferences.dayStart);
  const nightStart = startMinute(preferences.nightStart);
  return now => {
    // Evaluate the current wall clock even after clock corrections or DST jumps.
    const parts = localTime.formatToParts(now);
    const hour = Number(parts.find(part => part.type === 'hour')?.value);
    const minute = Number(parts.find(part => part.type === 'minute')?.value);
    const current = hour * 60 + minute;
    const isDay = dayStart < nightStart
      ? current >= dayStart && current < nightStart
      : current >= dayStart || current < nightStart;
    return isDay ? preferences.dayPalette : preferences.nightPalette;
  };
}

export function readAppearanceSchedule(body: unknown): AppearanceSchedule | undefined {
  return readAppearancePreferences(body)?.schedule;
}

export const defaultAppearanceSchedule = readAppearanceSchedule({})!;
