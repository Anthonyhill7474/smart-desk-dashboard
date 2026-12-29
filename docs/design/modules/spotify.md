# Music / Spotify
References: `spotify`, `lyrics`, `devices`; design v0.2. Existing
F022–F023, F026, F040–F045, F074, F077–F079; refinement F088 and
synthetic-only lyrics F089.
- Playing: artwork left, track/artist/album and progress right; accessible play/pause, previous/next, volume, active device indicator. Distinct idle, artwork unavailable and disconnected states.
- Lyrics: dedicated swipeable, tab-accessible subview with large active line,
  previous/future lines visibly differentiated and auto-scroll. F089 uses
  synthetic timed fixtures only. Derive position from the authoritative
  playback snapshot and elapsed time; resynchronise after track/seek/pause/resume.
  Avoid fighting manual scrolling; offer return to the current line. Show a
  clear unavailable state, and respect reduced motion.
- Devices: active device, available list, permitted volume and device actions only. F044 already implements device capability; do not duplicate it.
- Preserve physical playback controls across all three views. Test track change,
  long title, unavailable lyrics, stale playback, device failure and reduced
  motion. F074 remains separately gated for authorised lyrics research and
  provider/display rights; no unauthorised scraping or copied protected lyrics.
