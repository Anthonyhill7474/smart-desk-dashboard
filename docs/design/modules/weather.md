# Weather
References: `weather`, `weather-week`; design v0.2. F051–F054.
Current conditions, hourly and extended forecasts have clear temperature
hierarchy, location, provider attribution and update timestamps. F052 builds
fixture views against the shared foundation. Preserve loading, empty, stale
and unavailable states. Never label synthetic forecasts live; do not add a
live provider before F053 approval.
