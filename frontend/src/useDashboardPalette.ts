import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { getAppearancePreferences, saveAppearancePreferences } from './api';
import { defaultAppearanceSchedule, readAppearanceSchedule, type AppearancePreferences } from './appearance';

const preferenceRefreshMs = 30_000;

export function useDashboardPalette() {
  const [saved, setSaved] = useState<(Awaited<ReturnType<typeof getAppearancePreferences>> & { readAt: Date })>();
  const [draft, setDraft] = useState<AppearancePreferences>();
  const [readStatus, setReadStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading');
  const [saveStatus, setSaveStatus] = useState<'idle' | 'saving' | 'saved' | 'failed'>('idle');
  const request = useRef<AbortController>(undefined);
  const saving = useRef(false);
  const timeZone = saved?.timeZone;
  const preview = useMemo(() => draft && readAppearanceSchedule({ timeZone, appearance: draft }), [draft, timeZone]);
  const schedule = preview ?? saved?.schedule ?? defaultAppearanceSchedule;
  const [, setClockPalette] = useState(() => schedule(new Date()));

  const refresh = useCallback(async () => {
    if (saving.current) return;
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    try {
      const snapshot = await getAppearancePreferences(controller.signal);
      if (controller.signal.aborted) return;
      setSaved({ ...snapshot, readAt: new Date() });
      setReadStatus('ready');
    } catch {
      if (!controller.signal.aborted) setReadStatus('unavailable');
    }
  }, []);

  useEffect(() => {
    function resume() {
      if (document.visibilityState !== 'hidden') void refresh();
    }

    void refresh();
    const interval = setInterval(refresh, preferenceRefreshMs);
    document.addEventListener('visibilitychange', resume);
    return () => {
      request.current?.abort();
      clearInterval(interval);
      document.removeEventListener('visibilitychange', resume);
    };
  }, [refresh]);

  useEffect(() => {
    function updatePalette() {
      setClockPalette(schedule(new Date()));
    }

    updatePalette();
    const clock = setInterval(updatePalette, 1000);
    document.addEventListener('visibilitychange', updatePalette);
    return () => {
      clearInterval(clock);
      document.removeEventListener('visibilitychange', updatePalette);
    };
  }, [schedule]);

  const cancel = useCallback(() => {
    setDraft(undefined);
    setSaveStatus(current => current === 'saving' ? current : 'idle');
  }, []);

  function edit(value: AppearancePreferences) {
    setDraft(value);
    setSaveStatus('idle');
  }

  async function apply() {
    if (!draft || !preview || saving.current) return;
    saving.current = true;
    request.current?.abort();
    setSaveStatus('saving');
    try {
      const snapshot = await saveAppearancePreferences(draft);
      setSaved({ ...snapshot, readAt: new Date() });
      setReadStatus('ready');
      setDraft(undefined);
      setSaveStatus('saved');
    } catch {
      setSaveStatus('failed');
    } finally {
      saving.current = false;
    }
  }

  // Evaluate at render time as well as on clock ticks so edits and Cancel take effect immediately.
  const palette = schedule(new Date());
  return { palette, saved, draft, preview, readStatus, saveStatus, refresh, edit, apply, cancel };
}
