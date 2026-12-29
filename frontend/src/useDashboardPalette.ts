import { useEffect, useState } from 'react';
import { getAppearanceSchedule } from './api';
import { defaultAppearanceSchedule } from './appearance';

const preferenceRefreshMs = 30_000;

export function useDashboardPalette() {
  const [palette, setPalette] = useState(() => defaultAppearanceSchedule(new Date()));

  useEffect(() => {
    let schedule = defaultAppearanceSchedule;
    let request: AbortController | undefined;

    function updatePalette() {
      setPalette(schedule(new Date()));
    }

    async function refreshPreferences() {
      request?.abort();
      const controller = new AbortController();
      request = controller;
      try {
        const savedSchedule = await getAppearanceSchedule(controller.signal);
        if (controller.signal.aborted) return;
        schedule = savedSchedule;
        updatePalette();
      } catch {
        // Keep evaluating the last valid schedule if local storage or the API is unavailable.
      }
    }

    function resume() {
      if (document.visibilityState === 'hidden') return;
      updatePalette();
      void refreshPreferences();
    }

    void refreshPreferences();
    const clock = setInterval(updatePalette, 1000);
    const refresh = setInterval(refreshPreferences, preferenceRefreshMs);
    document.addEventListener('visibilitychange', resume);
    return () => {
      request?.abort();
      clearInterval(clock);
      clearInterval(refresh);
      document.removeEventListener('visibilitychange', resume);
    };
  }, []);

  return palette;
}
