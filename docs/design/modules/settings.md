# Settings
References: `settings`, `settings-display`, `settings-controls`; design v0.2.
F030, F041, F056, F067–F069, F081–F084.

Services show safe integration status and only separately authorised actions;
never expose secrets. Spotify offers Connect and Disconnect (F088, see
[spotify.md](spotify.md)); provider selection and credentials stay read-only. Appearance supports fixed mode with any of Paper, Carbon
or Midnight, and automatic mode with independent day/night palettes and start
times. Defaults: Automatic, Paper 07:00, Carbon 21:00, configured application
timezone or Australia/Melbourne. Reject identical day and night start times;
offer fixed mode for a constant palette. Preview changes immediately without
saving them. An explicit Apply action persists valid preferences; Cancel
discards the preview and restores the previously saved settings, recalculating
their effective theme for the current time. Rejected or failed saves must not
replace saved preferences. Persist applied preferences across restarts,
recalculate on startup, schedule updates while running without reloading or
resetting other state, handle overnight and DST transitions, and reject or
safely recover invalid values using documented defaults. No external service
is needed.

Page ordering remains F067-gated. Show hardware status and current control/RGB
mappings without making provider selection writable. Brightness, screen sleep
and other device preferences require separate approval and physical support.
Production excludes simulator injections. The settings mockup illustrates
concepts, not an already implemented or fully approved screen.
