import { readAppearancePreferences, type AppearancePreferences } from './appearance';

export class ApiError extends Error {
  constructor(
    public readonly kind: 'network' | 'http' | 'invalid-response',
    message: string,
    public readonly problemType?: string,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

async function getJson(path: string, resource: string, options: RequestInit): Promise<unknown> {
  const response = await request(path, resource, options);
  try {
    return await response.json();
  } catch {
    throw new ApiError('invalid-response', `The backend returned an invalid ${resource.toLowerCase()} response.`);
  }
}

async function request(path: string, resource: string, options: RequestInit): Promise<Response> {
  let response: Response;
  try {
    response = await fetch(path, options);
  } catch {
    throw new ApiError('network', 'Could not reach the backend.');
  }

  if (!response.ok) {
    let problemType: string | undefined;
    if (response.headers.get('Content-Type')?.split(';', 1)[0] === 'application/problem+json') {
      const problem: unknown = await response.json().catch(() => undefined);
      if (typeof problem === 'object' && problem !== null && 'type' in problem && typeof problem.type === 'string') {
        problemType = problem.type;
      }
    }
    throw new ApiError('http', `${resource} request failed (HTTP ${response.status}).`, problemType);
  }

  return response;
}

export async function getHealth(signal?: AbortSignal): Promise<{ status: 'healthy' }> {
  const body = await getJson('/api/health', 'Health', { signal });
  if (typeof body !== 'object' || body === null || !('status' in body) || body.status !== 'healthy') {
    throw new ApiError('invalid-response', 'The backend returned an invalid health response.');
  }

  return { status: body.status };
}

export type DashboardPage = { id: string; label: string };
export type NavigationSnapshot = { activePageId: string; pages: DashboardPage[] };

export type CalendarOccurrence = { id: string; title: string; seriesId: string | null } & (
  { kind: 'timed'; start: string; end: string; eventTimeZone: string }
  | { kind: 'allDay'; startDate: string; endDateExclusive: string }
);

export type CalendarSnapshot = {
  status: 'available' | 'empty' | 'loading' | 'unavailable';
  displayTimeZone: string;
  date: string;
  endDateExclusive: string;
  today: CalendarOccurrence[];
  upcoming: CalendarOccurrence[];
};

function isDateOnly(value: unknown): value is string {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const date = new Date(value);
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === value;
}

function isOffsetInstant(value: unknown): value is string {
  return typeof value === 'string' && /^\d{4}-\d{2}-\d{2}T.*(?:[+-]\d{2}:\d{2}|Z)$/.test(value)
    && isDateOnly(value.slice(0, 10)) && Number.isFinite(Date.parse(value));
}

function isCalendarOccurrence(value: unknown): value is CalendarOccurrence {
  if (typeof value !== 'object' || value === null
    || !('id' in value) || typeof value.id !== 'string'
    || !('title' in value) || typeof value.title !== 'string'
    || ('seriesId' in value && value.seriesId !== null && typeof value.seriesId !== 'string')
    || !('kind' in value)) return false;

  if (value.kind === 'allDay') {
    return 'startDate' in value && isDateOnly(value.startDate)
      && 'endDateExclusive' in value && isDateOnly(value.endDateExclusive)
      && value.startDate < value.endDateExclusive;
  }
  return value.kind === 'timed'
    && 'start' in value && isOffsetInstant(value.start)
    && 'end' in value && isOffsetInstant(value.end) && Date.parse(value.start) < Date.parse(value.end)
    && 'eventTimeZone' in value && typeof value.eventTimeZone === 'string';
}

export async function getCalendar(signal: AbortSignal): Promise<CalendarSnapshot> {
  const body = await getJson('/api/calendar', 'Calendar', { signal, cache: 'no-store' });
  if (typeof body === 'object' && body !== null
    && 'status' in body && (body.status === 'available' || body.status === 'empty'
      || body.status === 'loading' || body.status === 'unavailable')
    && 'date' in body && isDateOnly(body.date)
    && 'endDateExclusive' in body && isDateOnly(body.endDateExclusive)
    && Date.parse(body.endDateExclusive) - Date.parse(body.date) === 7 * 86_400_000
    && 'displayTimeZone' in body && typeof body.displayTimeZone === 'string'
    && 'today' in body && Array.isArray(body.today) && body.today.every(isCalendarOccurrence)
    && 'upcoming' in body && Array.isArray(body.upcoming) && body.upcoming.every(isCalendarOccurrence)) {
    try {
      new Intl.DateTimeFormat(undefined, { timeZone: body.displayTimeZone });
      return { status: body.status, date: body.date, endDateExclusive: body.endDateExclusive,
        displayTimeZone: body.displayTimeZone, today: body.today, upcoming: body.upcoming };
    } catch (error) {
      if (!(error instanceof RangeError)) throw error;
    }
  }
  throw new ApiError('invalid-response', 'The backend returned an invalid calendar response.');
}

type CurrentWeather = { observedAt: string; temperatureCelsius: number; conditions: string };
type HourlyWeather = { time: string; temperatureCelsius: number; conditions: string; precipitationProbabilityPercent: number };
export type DailyWeather = {
  date: string; highCelsius: number; lowCelsius: number; conditions: string; precipitationProbabilityPercent: number;
};
type WeatherForecast = { attribution: string; current: CurrentWeather | null; hourly: HourlyWeather[]; daily: DailyWeather[] };
export type WeatherReading = {
  location: { name: string; timeZone: string };
  forecast: WeatherForecast;
  lastUpdatedAt: string;
};
type WeatherSnapshot = { status: 'unavailable' } | ({ status: 'available' | 'stale' } & WeatherReading);

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isTemperature(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value);
}

function isPrecipitation(value: unknown): value is number {
  return isTemperature(value) && value >= 0 && value <= 100;
}

function isCurrentWeather(value: unknown): value is CurrentWeather {
  return isRecord(value) && isOffsetInstant(value.observedAt)
    && isTemperature(value.temperatureCelsius) && typeof value.conditions === 'string';
}

function isHourlyWeather(value: unknown): value is HourlyWeather {
  return isRecord(value) && isOffsetInstant(value.time) && isTemperature(value.temperatureCelsius)
    && typeof value.conditions === 'string' && isPrecipitation(value.precipitationProbabilityPercent);
}

function isDailyWeather(value: unknown): value is DailyWeather {
  return isRecord(value) && isDateOnly(value.date) && isTemperature(value.highCelsius)
    && isTemperature(value.lowCelsius) && typeof value.conditions === 'string'
    && isPrecipitation(value.precipitationProbabilityPercent);
}

function isWeatherForecast(value: unknown): value is WeatherForecast {
  return isRecord(value) && typeof value.attribution === 'string' && value.attribution.trim() !== ''
    && (value.current === null || isCurrentWeather(value.current))
    && Array.isArray(value.hourly) && value.hourly.every(isHourlyWeather)
    && Array.isArray(value.daily) && value.daily.every(isDailyWeather);
}

export async function getWeather(signal: AbortSignal): Promise<WeatherSnapshot> {
  const body = await getJson('/api/weather', 'Weather', { signal, cache: 'no-store' });
  if (isRecord(body)) {
    const { status, location, forecast, lastUpdatedAt } = body;
    if (status === 'unavailable' && forecast === null && lastUpdatedAt === null) return { status };
    if ((status === 'available' || status === 'stale') && isRecord(location)
      && typeof location.name === 'string' && location.name.trim() !== ''
      && typeof location.timeZone === 'string' && isWeatherForecast(forecast) && isOffsetInstant(lastUpdatedAt)) {
      try {
        new Intl.DateTimeFormat(undefined, { timeZone: location.timeZone });
        return { status, location: { name: location.name, timeZone: location.timeZone }, forecast, lastUpdatedAt };
      } catch (error) {
        if (!(error instanceof RangeError)) throw error;
      }
    }
  }
  throw new ApiError('invalid-response', 'The backend returned an invalid weather response.');
}

type BodyweightReading = { date: string; kilograms: number };
type WeeklyBodyweight = { weekStart: string; averageKilograms: number; readingCount: number };
type DailyNutrition = {
  date: string; caloriesKcal: number; proteinGrams: number; carbohydratesGrams: number; fatGrams: number;
  entryCount: number;
};
type TrainingSession = { date: string; name: string };
type WeeklyTraining = { weekStart: string; sessionCount: number };

export type FitnessSnapshot = {
  status: 'available' | 'partial' | 'empty' | 'invalid';
  bodyweight: BodyweightReading[];
  weeklyBodyweight: WeeklyBodyweight[];
  dailyNutrition: DailyNutrition[];
  trainingSessions: TrainingSession[];
  weeklyTraining: WeeklyTraining[];
};

function isMetric(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0;
}

function isCount(value: unknown): value is number {
  return isMetric(value) && Number.isSafeInteger(value) && value > 0;
}

function isBodyweight(value: unknown): value is BodyweightReading {
  return isRecord(value) && isDateOnly(value.date) && isMetric(value.kilograms) && value.kilograms > 0;
}

function isWeeklyBodyweight(value: unknown): value is WeeklyBodyweight {
  return isRecord(value) && isDateOnly(value.weekStart)
    && isMetric(value.averageKilograms) && value.averageKilograms > 0 && isCount(value.readingCount);
}

function isDailyNutrition(value: unknown): value is DailyNutrition {
  return isRecord(value) && isDateOnly(value.date) && isMetric(value.caloriesKcal)
    && isMetric(value.proteinGrams) && isMetric(value.carbohydratesGrams) && isMetric(value.fatGrams)
    && isCount(value.entryCount);
}

function isTrainingSession(value: unknown): value is TrainingSession {
  return isRecord(value) && isDateOnly(value.date) && typeof value.name === 'string' && value.name.trim() !== '';
}

function isWeeklyTraining(value: unknown): value is WeeklyTraining {
  return isRecord(value) && isDateOnly(value.weekStart) && isCount(value.sessionCount);
}

export async function getFitness(signal: AbortSignal): Promise<FitnessSnapshot> {
  const body = await getJson('/api/fitness', 'Fitness', { signal, cache: 'no-store' });
  if (isRecord(body)) {
    const { status, bodyweight, weeklyBodyweight, dailyNutrition, trainingSessions, weeklyTraining } = body;
    if ((status === 'available' || status === 'partial' || status === 'empty' || status === 'invalid')
      && Array.isArray(bodyweight) && bodyweight.every(isBodyweight)
      && Array.isArray(weeklyBodyweight) && weeklyBodyweight.every(isWeeklyBodyweight)
      && Array.isArray(dailyNutrition) && dailyNutrition.every(isDailyNutrition)
      && Array.isArray(trainingSessions) && trainingSessions.every(isTrainingSession)
      && Array.isArray(weeklyTraining) && weeklyTraining.every(isWeeklyTraining)) {
      const hasRecords = bodyweight.length > 0 || dailyNutrition.length > 0 || trainingSessions.length > 0;
      if (hasRecords === (status === 'available' || status === 'partial')) {
        return { status, bodyweight, weeklyBodyweight, dailyNutrition, trainingSessions, weeklyTraining };
      }
    }
  }
  throw new ApiError('invalid-response', 'The backend returned an invalid fitness response.');
}

type InvestmentQuote = {
  price: number; previousClose: number; quotedAt: string; delayMinutes: number; isDelayed: boolean;
  dailyChange: number; dailyChangePercent: number;
};

export type InvestmentInstrument = {
  symbol: string; name: string; kind: 'etf' | 'equity'; currency: string; marketStatus: 'open' | 'closed';
  quote: InvestmentQuote; history: { date: string; close: number | null }[];
};

export type InvestmentSnapshot = {
  status: 'available' | 'empty' | 'invalidConfiguration';
  source: 'synthetic'; asOf: string; instruments: InvestmentInstrument[];
};

function isInvestmentQuote(value: unknown): value is InvestmentQuote {
  return isRecord(value) && isMetric(value.price) && isMetric(value.previousClose) && value.previousClose > 0
    && isOffsetInstant(value.quotedAt) && isMetric(value.delayMinutes) && Number.isSafeInteger(value.delayMinutes)
    && value.isDelayed === (value.delayMinutes > 0)
    && Number.isFinite(value.dailyChange) && Number.isFinite(value.dailyChangePercent);
}

function isInvestmentInstrument(value: unknown): value is InvestmentInstrument {
  if (!isRecord(value) || typeof value.symbol !== 'string' || !/^[A-Z0-9]+$/.test(value.symbol)
    || typeof value.name !== 'string' || !value.name.trim() || (value.kind !== 'etf' && value.kind !== 'equity')
    || typeof value.currency !== 'string' || !/^[A-Z]{3}$/.test(value.currency)
    || (value.marketStatus !== 'open' && value.marketStatus !== 'closed') || !isInvestmentQuote(value.quote)
    || !Array.isArray(value.history)) return false;

  return value.history.every((point, index, history) => isRecord(point) && isDateOnly(point.date)
    && (index === 0 || history[index - 1].date < point.date)
    && (point.close === null || isMetric(point.close)));
}

export async function getInvestments(signal: AbortSignal): Promise<InvestmentSnapshot> {
  const body = await getJson('/api/investments', 'Investments', { signal, cache: 'no-store' });
  if (isRecord(body)) {
    const { status, source, asOf, instruments } = body;
    if ((status === 'available' || status === 'empty' || status === 'invalidConfiguration')
      && source === 'synthetic' && isOffsetInstant(asOf) && Array.isArray(instruments)
      && instruments.every(isInvestmentInstrument) && (status === 'available') === (instruments.length > 0)
      && new Set(instruments.map(instrument => instrument.symbol)).size === instruments.length) {
      return { status, source, asOf, instruments };
    }
  }
  throw new ApiError('invalid-response', 'The backend returned an invalid investments response.');
}

const preferencesPath = '/api/settings/preferences';

async function readAppearanceResponse(path: string, options: RequestInit) {
  const body = await getJson(path, 'Appearance preferences', options);
  const snapshot = readAppearancePreferences(body, options.method !== 'PUT');
  if (!snapshot) {
    throw new ApiError('invalid-response', 'The backend returned invalid appearance preferences.');
  }
  return snapshot;
}

export function getAppearancePreferences(signal: AbortSignal) {
  return readAppearanceResponse(preferencesPath, { signal });
}

export function saveAppearancePreferences(appearance: AppearancePreferences) {
  return readAppearanceResponse(`${preferencesPath}/appearance`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(appearance),
  });
}

export type DeviceSettingsSnapshot = {
  hardwareProvider: 'simulated' | 'unavailable';
  isHardwareAvailable: boolean;
};

export async function getDeviceSettings(signal: AbortSignal): Promise<DeviceSettingsSnapshot> {
  const body = await getJson('/api/settings', 'Device settings', { signal });
  if (typeof body !== 'object' || body === null
    || !('hardwareProvider' in body) || (body.hardwareProvider !== 'simulated' && body.hardwareProvider !== 'unavailable')
    || !('isHardwareAvailable' in body) || typeof body.isHardwareAvailable !== 'boolean') {
    throw new ApiError('invalid-response', 'The backend returned an invalid device settings response.');
  }
  return { hardwareProvider: body.hardwareProvider, isHardwareAvailable: body.isHardwareAvailable };
}

const spotifyConnectionStates = ['disconnected', 'configured', 'loading', 'available', 'stale', 'error'] as const;
type SpotifyConnectionState = typeof spotifyConnectionStates[number];
const spotifyAuthorizationModes = ['disabled', 'not-configured', 'configured'] as const;
export type IntegrationStatusSnapshot = {
  spotify: SpotifyConnectionState;
  spotifyAuthorization: typeof spotifyAuthorizationModes[number];
  spotifyPlaybackSelected: boolean;
  spotifyLoopbackAvailable: boolean;
};

export async function getIntegrationStatus(signal: AbortSignal): Promise<IntegrationStatusSnapshot> {
  const body = await getJson('/api/settings/integrations', 'Integration status', { signal });
  const spotify = typeof body === 'object' && body !== null && 'spotify' in body
    ? spotifyConnectionStates.find(state => state === body.spotify) : undefined;
  if (spotify === undefined || typeof body !== 'object' || body === null) {
    throw new ApiError('invalid-response', 'The backend returned an invalid integration status response.');
  }
  const authorization = 'spotifyAuthorization' in body
    ? spotifyAuthorizationModes.find(mode => mode === body.spotifyAuthorization) : undefined;
  return {
    spotify,
    spotifyAuthorization: authorization ?? 'disabled',
    spotifyPlaybackSelected: 'spotifyPlaybackSelected' in body && body.spotifyPlaybackSelected === true,
    spotifyLoopbackAvailable: 'spotifyLoopbackAvailable' in body && body.spotifyLoopbackAvailable === true,
  };
}

function isDashboardPage(page: unknown): page is DashboardPage {
  return typeof page === 'object' && page !== null
    && 'id' in page && typeof page.id === 'string'
    && 'label' in page && typeof page.label === 'string';
}

async function requestNavigation(options: RequestInit): Promise<NavigationSnapshot> {
  const body = await getJson('/api/navigation', 'Navigation', options);
  if (typeof body !== 'object' || body === null
    || !('activePageId' in body) || typeof body.activePageId !== 'string'
    || !('pages' in body) || !Array.isArray(body.pages) || !body.pages.every(isDashboardPage)
    || !body.pages.some(page => page.id === body.activePageId)) {
    throw new ApiError('invalid-response', 'The backend returned an invalid navigation response.');
  }

  return { activePageId: body.activePageId, pages: body.pages };
}

export function getNavigation(signal?: AbortSignal): Promise<NavigationSnapshot> {
  return requestNavigation({ signal });
}

export function selectPage(pageId: string, signal?: AbortSignal): Promise<NavigationSnapshot> {
  return requestNavigation({
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ pageId }),
    signal,
  });
}

type PlaybackTrack = {
  title: string;
  artist: string;
  album: string;
  artworkUrl: string | null;
  durationMs: number;
  spotifyUrl?: string;
  lyricsFixtureId?: string;
};

export type PlaybackSnapshot = {
  track: PlaybackTrack | null;
  progressMs: number;
  isPlaying: boolean;
  volume: number | null;
  device: string | null;
  isReadOnly?: boolean;
  isSpotify?: boolean;
  canChangeVolume?: boolean;
};

export type PlaybackAction = 'play' | 'pause' | 'previous' | 'next';

const playbackPath = '/api/playback';

function isNonnegativeInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
}

function isPlaybackTrack(track: unknown): track is PlaybackTrack {
  return typeof track === 'object' && track !== null
    && 'title' in track && typeof track.title === 'string'
    && 'artist' in track && typeof track.artist === 'string'
    && 'album' in track && typeof track.album === 'string'
    && 'artworkUrl' in track && (track.artworkUrl === null || typeof track.artworkUrl === 'string')
    && (!('spotifyUrl' in track) || (typeof track.spotifyUrl === 'string'
      && /^https:\/\/open\.spotify\.com\/track\/[a-zA-Z0-9]{22}$/.test(track.spotifyUrl)))
    && (!('lyricsFixtureId' in track) || typeof track.lyricsFixtureId === 'string')
    && 'durationMs' in track && isNonnegativeInteger(track.durationMs) && track.durationMs > 0;
}

async function requestPlayback(path: string, options: RequestInit): Promise<PlaybackSnapshot> {
  const body = await getJson(path, 'Playback', options);
  if (typeof body !== 'object' || body === null
    || !('track' in body) || (body.track !== null && !isPlaybackTrack(body.track))
    || !('progressMs' in body) || !isNonnegativeInteger(body.progressMs)
    || body.progressMs > (body.track?.durationMs ?? 0)
    || !('isPlaying' in body) || typeof body.isPlaying !== 'boolean'
    || !('volume' in body) || (body.volume !== null && (!isNonnegativeInteger(body.volume) || body.volume > 100))
    || ('isReadOnly' in body && typeof body.isReadOnly !== 'boolean')
    || ('isSpotify' in body && typeof body.isSpotify !== 'boolean')
    || ('canChangeVolume' in body && typeof body.canChangeVolume !== 'boolean')
    || !('device' in body) || (body.device !== null && typeof body.device !== 'string')) {
    throw new ApiError('invalid-response', 'The backend returned an invalid playback response.');
  }

  return {
    track: body.track, progressMs: body.progressMs, isPlaying: body.isPlaying,
    volume: body.volume, device: body.device, isReadOnly: 'isReadOnly' in body && body.isReadOnly === true,
    isSpotify: 'isSpotify' in body && body.isSpotify === true,
    canChangeVolume: 'canChangeVolume' in body && body.canChangeVolume === true,
  };
}

export function getPlayback(signal: AbortSignal): Promise<PlaybackSnapshot> {
  return requestPlayback(playbackPath, { signal });
}

export function sendPlaybackAction(action: PlaybackAction, signal: AbortSignal): Promise<PlaybackSnapshot> {
  return requestPlayback(`${playbackPath}/${action}`, { method: 'POST', signal });
}

export function setPlaybackVolume(volume: number, signal: AbortSignal): Promise<PlaybackSnapshot> {
  return requestPlayback(`${playbackPath}/volume`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ volume }),
    signal,
  });
}

export type PlaybackDevice = { id: string | null; name: string; isActive: boolean; isSelectable: boolean };

function isPlaybackDevice(device: unknown): device is PlaybackDevice {
  return typeof device === 'object' && device !== null
    && 'id' in device && (device.id === null || typeof device.id === 'string')
    && 'name' in device && typeof device.name === 'string'
    && 'isActive' in device && typeof device.isActive === 'boolean'
    && 'isSelectable' in device && typeof device.isSelectable === 'boolean'
    && (!device.isSelectable || (typeof device.id === 'string' && device.id.trim().length > 0));
}

export async function getPlaybackDevices(signal: AbortSignal): Promise<PlaybackDevice[]> {
  const body = await getJson(`${playbackPath}/devices`, 'Playback devices', { signal });
  if (!Array.isArray(body) || !body.every(isPlaybackDevice)) {
    throw new ApiError('invalid-response', 'The backend returned an invalid playback devices response.');
  }
  return body;
}

export function selectPlaybackDevice(deviceId: string, signal: AbortSignal): Promise<PlaybackSnapshot> {
  return requestPlayback(`${playbackPath}/device`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ deviceId }),
    signal,
  });
}

export function playbackErrorMessage(error: unknown): string {
  switch (error instanceof ApiError ? error.problemType : undefined) {
    case 'urn:smartdesk:playback:disconnected': return 'Spotify is disconnected.';
    case 'urn:smartdesk:playback:rate-limited': return 'Spotify playback is rate limited. Try again later.';
    case 'urn:smartdesk:playback:unsupported': return 'This playback action is unsupported.';
    case 'urn:smartdesk:playback:device-unavailable': return 'The playback device is unavailable.';
    case 'urn:smartdesk:playback:timed-out': return 'Playback request timed out.';
    default: return 'Playback unavailable.';
  }
}

export const maxFocusDurationSeconds = 2_147_483_647;
const focusTimerPath = '/api/focus-timer';
const focusTimerStatuses = ['Idle', 'Running', 'Paused', 'Completed'] as const;
type FocusTimerStatus = typeof focusTimerStatuses[number];
export type FocusTimerAction = 'start' | 'pause' | 'resume' | 'reset';
export type FocusTimerSnapshot = {
  sessionId: number;
  status: FocusTimerStatus;
  durationSeconds: number;
  remainingMs: number;
};

export function isFocusDuration(value: unknown): value is number {
  return isNonnegativeInteger(value) && value > 0 && value <= maxFocusDurationSeconds;
}

function isFocusTimerStatus(value: unknown): value is FocusTimerStatus {
  return focusTimerStatuses.some(status => status === value);
}

async function requestFocusTimer(path: string, options: RequestInit): Promise<FocusTimerSnapshot> {
  const body = await getJson(path, 'Focus timer', options);
  if (typeof body !== 'object' || body === null
    || !('sessionId' in body) || !isNonnegativeInteger(body.sessionId)
    || !('status' in body) || !isFocusTimerStatus(body.status)
    || !('durationSeconds' in body) || !isFocusDuration(body.durationSeconds)
    || !('remainingMs' in body) || !isNonnegativeInteger(body.remainingMs)
    || body.remainingMs > body.durationSeconds * 1000) {
    throw new ApiError('invalid-response', 'The backend returned an invalid focus timer response.');
  }

  return {
    sessionId: body.sessionId, status: body.status,
    durationSeconds: body.durationSeconds, remainingMs: body.remainingMs,
  };
}

export function getFocusTimer(signal: AbortSignal): Promise<FocusTimerSnapshot> {
  return requestFocusTimer(focusTimerPath, { signal });
}

export function sendFocusTimerAction(action: FocusTimerAction, signal: AbortSignal): Promise<FocusTimerSnapshot> {
  return requestFocusTimer(`${focusTimerPath}/${action}`, { method: 'POST', signal });
}

export function setFocusTimerDuration(durationSeconds: number, signal: AbortSignal): Promise<FocusTimerSnapshot> {
  return requestFocusTimer(`${focusTimerPath}/duration`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ durationSeconds }),
    signal,
  });
}

export type LocalTask = { id: string; title: string; isCompleted: boolean };
const tasksPath = '/api/tasks';

export type DailyPrioritiesSnapshot = {
  date: string;
  refreshAfterMs: number;
  priorities: LocalTask[];
  availableTasks: LocalTask[];
};

export function isTaskStorageCorrupted(error: unknown): boolean {
  return error instanceof ApiError && error.problemType === 'urn:smart-desk-dashboard:problem:task-storage-corrupted';
}

function isLocalTask(task: unknown): task is LocalTask {
  return typeof task === 'object' && task !== null
    && 'id' in task && typeof task.id === 'string'
    && 'title' in task && typeof task.title === 'string'
    && 'isCompleted' in task && typeof task.isCompleted === 'boolean';
}

export async function getTasks(signal: AbortSignal): Promise<LocalTask[]> {
  const body = await getJson(tasksPath, 'Tasks', { signal });
  if (!Array.isArray(body) || !body.every(isLocalTask)) {
    throw new ApiError('invalid-response', 'The backend returned an invalid task list.');
  }
  return body;
}

async function requestPriorities(path: string, options: RequestInit): Promise<DailyPrioritiesSnapshot> {
  const body = await getJson(path, 'Daily priorities', options);
  if (typeof body !== 'object' || body === null || !('date' in body) || !isDateOnly(body.date)
    || !('refreshAfterMs' in body) || typeof body.refreshAfterMs !== 'number'
    || !Number.isSafeInteger(body.refreshAfterMs) || body.refreshAfterMs <= 0 || body.refreshAfterMs > 90_000_000
    || !('priorities' in body) || !Array.isArray(body.priorities) || !body.priorities.every(isLocalTask)
    || !('availableTasks' in body) || !Array.isArray(body.availableTasks) || !body.availableTasks.every(isLocalTask)) {
    throw new ApiError('invalid-response', 'The backend returned invalid daily priorities.');
  }
  return { date: body.date, refreshAfterMs: body.refreshAfterMs, priorities: body.priorities, availableTasks: body.availableTasks };
}

export function getDailyPriorities(signal: AbortSignal): Promise<DailyPrioritiesSnapshot> {
  return requestPriorities(`${tasksPath}/priorities`, { signal });
}

export function updateDailyPriority(date: string, id: string, assigned: boolean): Promise<DailyPrioritiesSnapshot> {
  return requestPriorities(`${tasksPath}/priorities/${date}/${encodeURIComponent(id)}`, {
    method: assigned ? 'PUT' : 'DELETE',
  });
}

async function requestTask(path: string, options: RequestInit): Promise<LocalTask> {
  const body = await getJson(path, 'Task', options);
  if (!isLocalTask(body)) {
    throw new ApiError('invalid-response', 'The backend returned an invalid task.');
  }
  return body;
}

export function createTask(title: string): Promise<LocalTask> {
  return requestTask(tasksPath, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ title }),
  });
}

export function completeTask(id: string): Promise<LocalTask> {
  return requestTask(`${tasksPath}/${encodeURIComponent(id)}/complete`, { method: 'PUT' });
}

export async function removeTask(id: string): Promise<void> {
  await request(`${tasksPath}/${encodeURIComponent(id)}`, 'Task', { method: 'DELETE' });
}
