import { useEffect } from 'react';
import { appearanceTimeError, type DashboardPalette } from './appearance';
import { ErrorState, LoadingState } from './DashboardStates';
import type { useDashboardPalette } from './useDashboardPalette';

const paletteNames: Record<DashboardPalette, string> = {
  paper: 'Paper',
  carbon: 'Carbon',
  midnight: 'Midnight',
};
const palettes = Object.keys(paletteNames) as DashboardPalette[];
const periods = ['day', 'night'] as const;

export function AppearanceSettings({
  palette, saved, draft, preview, readStatus, saveStatus, refresh, edit, apply, cancel,
}: ReturnType<typeof useDashboardPalette>) {
  useEffect(() => cancel, [cancel]);

  if (!saved) {
    return readStatus === 'loading'
      ? <LoadingState message="Loading appearance preferences…" />
      : <ErrorState message="Appearance preferences unavailable." onRetry={() => void refresh()} />;
  }

  const savedAppearance = saved.appearance;
  const value = draft ?? savedAppearance;
  const saving = saveStatus === 'saving';
  const timeError = appearanceTimeError(value.dayStart, value.nightStart);

  function selectFixed(fixedPalette = value.fixedPalette) {
    const { dayStart, nightStart } = timeError ? savedAppearance : value;
    edit({ ...value, mode: 'fixed', fixedPalette, dayStart, nightStart });
  }

  return (
    <>
      {readStatus === 'unavailable' && (
        <ErrorState message={`Could not refresh appearance preferences. Last read at ${saved.readAt.toLocaleTimeString()}.`}
          onRetry={() => void refresh()} />
      )}
      <div className="appearance">
        <section className="appearance__panel" aria-labelledby="appearance-mode-heading">
          <h2 id="appearance-mode-heading">Appearance mode</h2>
          <div className="appearance__options" role="group" aria-labelledby="appearance-mode-heading">
            <button type="button" disabled={saving} aria-pressed={value.mode === 'automatic'}
              onClick={() => edit({ ...value, mode: 'automatic' })}>Automatic</button>
            <button type="button" disabled={saving} aria-pressed={value.mode === 'fixed'}
              onClick={() => selectFixed()}>Fixed</button>
          </div>

          <h3 id="fixed-palette-heading">Fixed palette</h3>
          <div className="appearance__options" role="group" aria-labelledby="fixed-palette-heading">
            {palettes.map(option => (
              <button type="button" key={option} data-theme={option} className="appearance__swatch"
                disabled={saving} aria-pressed={value.mode === 'fixed' && value.fixedPalette === option}
                onClick={() => selectFixed(option)}>{paletteNames[option]}</button>
            ))}
          </div>

          <p role="status">
            {saving ? 'Saving appearance…' : saveStatus === 'saved' ? 'Appearance saved.' : null}
            {' '}{preview ? 'Preview' : 'Current palette'} · {paletteNames[palette]}
          </p>
          {draft && preview && <p className="appearance__note">Apply to save this preview.</p>}
          {draft && saveStatus === 'failed' && <p role="alert">Could not save appearance. Retry Apply or choose Cancel.</p>}
          <div className="appearance__options">
            <button className="appearance__apply" type="button" disabled={saving || !preview}
              onClick={() => void apply()}>Apply</button>
            <button type="button" disabled={saving || !draft} onClick={cancel}>Cancel</button>
          </div>
        </section>

        <section className="appearance__panel" aria-labelledby="automatic-schedule-heading">
          <h2 id="automatic-schedule-heading">Automatic schedule</h2>
          <fieldset className="appearance__schedule" disabled={saving || value.mode !== 'automatic'}
            aria-labelledby="automatic-schedule-heading">
            {periods.map(period => {
              const label = period === 'day' ? 'Daytime' : 'Nighttime';
              const paletteField = `${period}Palette` as const;
              const startField = `${period}Start` as const;
              return (
                <div className="appearance__period" key={period}>
                  <label>{label} palette
                    <select value={value[paletteField]}
                      onChange={event => edit({ ...value, [paletteField]: event.currentTarget.value as DashboardPalette })}>
                      {palettes.map(option => <option key={option} value={option}>{paletteNames[option]}</option>)}
                    </select>
                  </label>
                  <label>{label} start
                    <input type="time" value={value[startField]} required
                      aria-invalid={timeError ? true : undefined} aria-describedby="appearance-time-note"
                      onChange={event => edit({ ...value, [startField]: event.currentTarget.value })} />
                  </label>
                </div>
              );
            })}
          </fieldset>
          <p>Application timezone · {saved.timeZone}</p>
          <p id="appearance-time-note" role={timeError ? 'alert' : undefined} className="appearance__note">
            {timeError ?? 'Choose different start times, or use fixed mode.'}
          </p>
        </section>
      </div>
    </>
  );
}
