export type DashboardPalette = 'paper' | 'carbon' | 'midnight';
export type AppearanceSchedule = (now: Date) => DashboardPalette;

const defaultTimeZone = 'Australia/Melbourne';
const defaultAppearance = {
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

function startMinute(value: unknown): number | undefined {
  if (typeof value !== 'string' || value.length !== 5 || !/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(value)) {
    return undefined;
  }
  return Number(value.slice(0, 2)) * 60 + Number(value.slice(3));
}

export function readAppearanceSchedule(body: unknown): AppearanceSchedule | undefined {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) return undefined;
  const timeZone = 'timeZone' in body ? body.timeZone : defaultTimeZone;
  const appearance = 'appearance' in body ? body.appearance : defaultAppearance;
  if (typeof timeZone !== 'string' || !/^[A-Za-z]/.test(timeZone)
    || typeof appearance !== 'object' || appearance === null
    || !('mode' in appearance) || (appearance.mode !== 'automatic' && appearance.mode !== 'fixed')
    || !('fixedPalette' in appearance) || !isPalette(appearance.fixedPalette)
    || !('dayPalette' in appearance) || !isPalette(appearance.dayPalette)
    || !('nightPalette' in appearance) || !isPalette(appearance.nightPalette)) return undefined;

  const { mode, fixedPalette, dayPalette, nightPalette } = appearance;
  const dayStart = startMinute('dayStart' in appearance ? appearance.dayStart : undefined);
  const nightStart = startMinute('nightStart' in appearance ? appearance.nightStart : undefined);
  if (dayStart === undefined || nightStart === undefined || dayStart === nightStart) return undefined;

  let localTime: Intl.DateTimeFormat;
  try {
    localTime = new Intl.DateTimeFormat('en-GB', { timeZone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
  } catch (error) {
    if (error instanceof RangeError) return undefined;
    throw error;
  }
  if (mode === 'fixed') return () => fixedPalette;

  return now => {
    // Evaluate the current wall clock even after clock corrections or DST jumps.
    const parts = localTime.formatToParts(now);
    const hour = Number(parts.find(part => part.type === 'hour')?.value);
    const minute = Number(parts.find(part => part.type === 'minute')?.value);
    const current = hour * 60 + minute;
    const isDay = dayStart < nightStart
      ? current >= dayStart && current < nightStart
      : current >= dayStart || current < nightStart;
    return isDay ? dayPalette : nightPalette;
  };
}

export const defaultAppearanceSchedule = readAppearanceSchedule({})!;
