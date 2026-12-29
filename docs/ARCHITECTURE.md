# Smart Desk Dashboard architecture

## Application boundaries

The dashboard is a modular monolith with one ASP.NET Core host and a React
frontend. The backend owns the active page, mock playback, focus timer,
hardware availability and task persistence. The browser renders those values,
handles touch input and supplies the locale and timezone for the Home clock.

| Area | Responsibility |
| --- | --- |
| Home | Composes the browser-local clock, backend and hardware status, registered shortcuts, and independent module summaries from existing APIs. |
| Spotify | The playback API and page controls use the same injected `IPlaybackProvider`. The default `MockPlayback` fixtures need no account. |
| Calendar API | `CalendarSchedule` reads expanded occurrences through `ICalendarProvider`. The mock uses synthetic data and requires no account. |
| Weather API | `WeatherForecastCache` reads and caches forecasts through `IWeatherProvider`. The mock uses synthetic data and requires no account or network. |
| Fitness API | `FitnessMapper` maps synthetic worksheet rows into read-only trends and summaries without an account or network. |
| Investments API | `MockInvestmentData` serves a configured watchlist of synthetic instruments and historical prices. |
| Productivity | Uses `FocusTimer` for timing and `LocalTaskStore` for task persistence. `FocusTimerLighting` turns timer state into LED 3 output. |
| Device Settings | Displays read-only hardware and integration status with the browser timezone. |
| Shared dashboard | `DashboardNavigation` and `DashboardState` hold page selection and hardware state. `GlobalNavigationControls` and `PageControls` resolve hardware actions. |

Touch invokes REST actions. Simulated input enters through
`SimulatedHardwareProvider`, whose ordered event stream is read by
`HardwareEventConsumer`. The dispatcher applies global mappings before
contextual actions. Both input paths use the same backend navigation,
playback and timer state. The UI reads fresh module snapshots after mapped
controls arrive through the dashboard hub.

`IPlaybackProvider` accepts async reads and commands, including relative volume
and play/pause toggle for the encoder. The default mock preserves its atomic
state changes. The hardware consumer awaits each mapped action before reading
the next event, preserving the existing bounded queue and input order. An
asynchronous provider call releases the dashboard state lock while it is
pending, so touch navigation can continue. Providers should honor cancellation,
bound their I/O and handle concurrent calls from REST and hardware. The shared
playback service logs provider exceptions without private details. REST reports
typed playback failures, and hardware dispatch continues after a failed
command. The Spotify provider serializes commands and polls, serves player
snapshots from memory and publishes revisions through the dashboard hub.

`IHardwareProvider` is the dependency-injected boundary for lifecycle,
availability, logical input events and LED writes. Application services use
logical button, encoder and LED IDs. A single hosted worker owns provider
initialization, the event reader, reconnects and disposal. Initialization,
stream and LED write failures are logged and report hardware unavailable
through Device Settings and the dashboard state. Touch actions and host health
remain available. The worker waits one second between recovery attempts and
finishes the prior read before reinitializing. Providers must honor cancellation
and support repeated initialization after a failed attempt or connection.
Shutdown cancels reads and retry work before disposing the provider.

`LedOutput` sends module colours and simulator overrides through the worker
and tracks successfully applied colours. After reconnect, the focus timer
lighting worker refreshes its current indication. Failed commands are reported
as unavailable and are not replayed. A simulated disconnect is controlled through
the existing simulator endpoint. The default unavailable fallback stays idle.
A Raspberry Pi provider can use the same contract once the physical integration
is approved.

The simulator uses a FIFO with 128 shared pending slots and one
disconnect-only slot. Button edges and encoder detents occupy one slot each;
an encoder click needs two. Input that arrives while disconnected or without
enough slots receives HTTP 503 and can be retried. Reconnect also requires
enough capacity to queue its transition and leave room for a future disconnect.
The dispatcher applies all accepted inputs in order and retains only the most
recent configured number of diagnostic events.

## Trusted configuration and environment gates

Provider and storage choices are startup configuration controlled by the
operator. Browser requests to Device Settings can only read the hardware and
integration summaries. Use the Development launch profile on loopback for
simulator work.

| Setting or gate | Behavior |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` or `--environment` | The Development profile selects Development. Development enables diagnostic routes and retained hardware history. Production disables both. |
| `Hardware__Provider=Simulated` | Selects simulated hardware only in Development. Any other selection, a missing value, or Production uses the unavailable fallback. |
| `Hardware__EventHistoryCapacity` | Sets the Development history limit, default 100. Zero disables retention. |
| `Playback__Provider` or `--Playback:Provider` | Omit or select `Mock` for local playback in both environments. `Unavailable` and unrecognized values select the fallback that returns HTTP 503 for playback operations. |
| `Integrations__Spotify__Provider=Spotify` | Selects the backend OAuth lifecycle, which requires a client ID and the exact registered loopback callback. |
| `Integrations__OAuth__Storage=Keychain` | Selects macOS Keychain persistence; other platforms fail closed. Omit for process-memory-only authorization. The owner launcher sets this only in Spotify mode. |
| `Spotify__Enabled=true` or `--Spotify:Enabled true` | Enables Spotify connection status in Device Settings. With no status source, it reports configured. The default reports disconnected. |
| `Tasks__DataDirectory` or `--Tasks:DataDirectory` | Selects the directory for `tasks.json`. Relative paths resolve from the backend content root. See the [storage and reset procedure](../README.md#local-task-api). |
| `Preferences__DataDirectory` or `--Preferences:DataDirectory` | Selects the directory for `preferences.json`. Relative paths resolve from the backend content root. See the [preferences API and recovery procedure](../README.md#dashboard-preferences-api). |
| `Calendar__MockScenario` or `--Calendar:MockScenario` | Omit or use `events` for synthetic events. Use `empty`, `loading`, or `unavailable` to hold the mock in that state. Unrecognized values produce `unavailable`. |
| `Weather__Location__Name`, `Weather__Location__Latitude`, `Weather__Location__Longitude`, `Weather__Location__TimeZone` | Omit the location section to use Melbourne. To override it, set all four values. Use a name of 1–100 characters, invariant decimal coordinates within ±90 and ±180 degrees, and an available IANA timezone ID. Invalid configuration makes weather unavailable. |
| `Weather__MockScenario` or `--Weather:MockScenario` | Omit or use `forecast` for synthetic weather. Use `unavailable` to simulate an outage. Unrecognized values produce `unavailable`. |
| `Investments__Watchlist` or `--Investments:Watchlist` | Startup comma-separated list of synthetic symbols. Omit for both fixtures or supply a blank value for an empty watchlist. |
| `BACKEND_URL` | Sets the Vite development proxy target. The default is `http://127.0.0.1:5080`. The proxy forwards same-origin HTTP and WebSocket traffic under `/api`. |
| Simulator UI and routes | The UI requires a Vite development build and an HTTP 204 capability check. The server maps the simulator APIs and LED hub only when the Development simulator is selected. In Production these routes and the developer diagnostics return HTTP 404. |

In Production, ASP.NET Core serves the frontend alongside REST and SignalR
on one origin. The host reads published `wwwroot/` assets, or the Vite build in
`frontend/dist/` when run from the backend project. The browser suite passes
`--webroot` to use a temporary frontend build. Unmatched GET and HEAD client
paths receive the dashboard shell. The `/api` namespace stays with API
routing and problem responses, and missing assets under `/assets` return
404. Raspberry Pi packaging and kiosk startup are tracked separately.

## Mock calendar API

`GET /api/calendar` returns a read-only JSON snapshot with `Cache-Control:
no-store`. The mock is available in Development and Production. The
`status` field is `available`, `empty`, `loading`, or `unavailable`.
Each uses HTTP 200 and the last three states return empty event arrays.

The window starts at the current `date` in the `displayTimeZone`
(`Australia/Melbourne`) and ends at `endDateExclusive`, seven local calendar
days later. `today` includes occurrences that overlap the current local day.
`upcoming` includes timed occurrences starting at or after the snapshot time
and all-day occurrences starting on a later date, up to the exclusive window
end. A timed event later today can appear in both arrays. Both arrays are
ordered by start.

Each item has an occurrence `id`, a `title`, and an optional `seriesId`.
Items with `kind: "timed"` have offset-bearing `start` and `end` values
converted to Melbourne and retain their original `eventTimeZone`. Items
with `kind: "allDay"` carry a `startDate` and an `endDateExclusive` without
time conversion. The mock supplies individual occurrences with stable IDs
for its recurring fixtures. The API has no write routes.

The Calendar page and the Home next-event summary share one in-memory
snapshot. While either page is active, the frontend reads the calendar
once per minute. If a refresh fails or the provider is still loading,
the last successful snapshot stays visible with its update time and
stale status. The frontend does not store calendar details on disk or send
them to diagnostics.

The week view shows the seven local dates in the API window, starting
today. The day view uses the same window when opened from a week column.
The backend registers Calendar after Spotify and routes
encoder rotation through `PageControls`. Dashboard snapshots carry a
signed count of Calendar encoder steps so that clients can apply the net
movement even when intermediate SignalR snapshots are coalesced. The
selected view and scroll position are presentation state. Buttons 1–3
continue to use shared backend navigation.

## Mock weather API

`GET /api/weather` returns a read-only JSON snapshot with HTTP 200 and
`Cache-Control: no-store` in Development and Production. The snapshot carries
the configured `location`, UTC `lastAttemptAt` and `lastUpdatedAt`, and a
`forecast` with synthetic attribution, current conditions, 24 hourly
entries and seven daily entries starting today. Temperatures use Celsius.
Hourly and daily precipitation probabilities are percentages. Current and
hourly times include offsets for the location timezone. Daily dates are local
calendar dates.

The first read starts a shared refresh. After a refresh completes, reads
reuse its snapshot for ten minutes, including after a failure. The next
read starts a new refresh. There is no background polling. One refresh
serves concurrent readers and times out after four seconds. A successful
refresh returns `available`. A failed refresh returns `stale` with the
last successful forecast and update time, or `unavailable` with a null
forecast and update time if no refresh has succeeded. Invalid location
settings return `unavailable` with a null location and attempt time before
calling the provider. The cache is process-local.

Weather and the Home weather summary share one in-memory reading. The browser
reads the endpoint on entry from another module and once per minute while
Weather or Home is open. The Today tab shows current conditions, up to six
hourly forecasts, and up to three following days. Week shows the full daily
forecast. Times are formatted in the weather location's timezone. Both pages
display the provider attribution and the backend's last successful update time.
A failed read keeps the last usable forecast visible with a stale indicator.

Weather sits between Calendar and Productivity. Its contextual encoder mapping
selects Week clockwise and Today counter-clockwise. Each rotation publishes
the requested section and its revision in `weatherSectionRequest` on the
dashboard snapshot. The browser applies fresh requests while Weather is active.
Tabs, swipes and the current selection stay local to the open dashboard.
Buttons 1–3 continue to use the shared backend navigation.

## Mock fitness API

`GET /api/fitness` returns HTTP 200 and `Cache-Control: no-store` in
Development and Production. The backend maps the in-memory demo worksheets
once per process. There are no fitness write routes or runtime fitness
settings. The explicit `FitnessSchema` passed to the mapper supplies a
worksheet name, date column, exact .NET date format and metric columns per
dataset. Formats must preserve the day, month and full year. Dates and
decimal values use invariant culture. Values use kilograms, kilocalories
and grams. Numeric cells must be nonnegative and at most 2,147,483,647.
Bodyweight must also be positive.

`bodyweight` and `trainingSessions` are chronological. `weeklyBodyweight`
averages the recorded readings in each Monday–Sunday week and includes the
reading count. `dailyNutrition` sums logged calories, protein, carbohydrates
and fat for each recorded date and includes the entry count.
`weeklyTraining` counts the recorded sessions by Monday start date.
Each valid row contributes once. Dates are calendar dates without timezone
conversion. Gaps are left unfilled.

The snapshot status is `available` for valid data, `empty` for empty
worksheets, `partial` when some records are valid and some issues were
found, or `invalid` when issues leave no valid records. Invalid rows are
excluded before aggregation. Issues include the logical dataset, original
row number, logical field and a code (`missing`, `invalid` or
`invalidFormat`). A dataset-level issue has a null row number. Raw cells,
worksheet names and column names are excluded from diagnostics. The Fitness app and Home
shortcut share an in-memory snapshot. Fitness shows the latest recorded
weekly averages and counts, daily nutrition totals, and dated training
sessions. The bodyweight and energy charts cover the seven calendar days
ending at the latest date for each series. The frontend labels the data as
synthetic and retains the last loaded snapshot and load time after a failed
read. Global buttons can reach Fitness between Productivity and Settings.
Fitness subviews use touch and keyboard navigation. F060 separately requires
the reviewed live schema and authorization.

## Mock investments API

`GET /api/investments` returns HTTP 200 and `Cache-Control: no-store` in
Development and Production. The default startup watchlist is `SYNTHETF`,
an AUD ETF fixture, followed by `SYNTHEQ`, a USD equity fixture. To select or
reorder instruments, set `Investments__Watchlist` to a value such as
`SYNTHEQ,SYNTHETF` and restart the backend. Matching is case-insensitive
and ignores whitespace around each symbol. Duplicate symbols, empty entries
within a list and unknown symbols produce `invalidConfiguration` with no
instruments. The other status values are `available` and `empty`.

Every response has `source: "synthetic"` and a fixed UTC `asOf` timestamp.
Each instrument reports its currency, kind and simulated market status at
`asOf`. The quote includes its own UTC timestamp, delay flag and simulated
delay in minutes. A closed-market fixture can have an older closing quote
with zero feed delay. Daily change is price minus the previous close in the
instrument's currency. Percentage change uses the previous close as its
base and rounds to two decimal places. History lists closing prices in the
same currency by ascending market-local date. A null close marks a missing
observation. The fixtures are fixed and make no claims about current markets.
There are no write routes, provider requests or brokerage credentials.

The Investments app sits between Fitness and Device Settings in the shared
rail. Its Watchlist and History tabs support touch, keyboard and swipe
navigation. Selecting a watchlist row opens the instrument's read-only
details and chart. Selection stays in memory for the current dashboard
session. Charts plot closes in the instrument's currency by calendar date
and leave a gap at missing observations. Market status describes the fixture
snapshot, while quote times are displayed in UTC. Home shares the watchlist
snapshot and summarizes the first configured instrument. If a later request
fails, the last usable prices remain visible with the original snapshot time.

## Dashboard appearance

The [v0.2 design pack](design/README.md) defines a single shared component
system with semantic theme tokens for Paper, Carbon and Midnight. F081
implements the tokens in `frontend/src/dashboard-theme.css` and uses them
for the existing shell, panels and controls. The `DashboardShell` palette
prop updates a data attribute on the mounted dashboard. The development
simulator is outside the dashboard palette scope. Controls use
a higher-contrast border role alongside the v0.2 decorative border.
Typography uses local system fonts. F085 gives the shared shell an independently
scrollable content region above the bottom app rail. Rail labels wrap and the
active button uses the accent palette roles and `aria-current="page"`.

F082 adds mode, fixed palette, and independent day and night palettes and
local start times to the F056 non-secret preference store. The schedule uses
the same application timezone as the general preferences. Files created
before F082 get default appearance on read. Older clients can update
general preferences without changing saved appearance. The preferences
route reports invalid input or storage errors and preserves corrupt files
for repair. Navigation, tasks and playback run independently.

F083 reads saved preferences from the local API on startup, every 30 seconds
and when the dashboard becomes visible. The browser evaluates the schedule
against the configured timezone once per second using its local timezone
database. Each start is inclusive. If day starts after night, the day palette
spans midnight. After a skipped hour the new wall time determines the palette
immediately, and a repeated hour is evaluated on each pass. With an unavailable
preferences response the dashboard continues using the last valid schedule or
the Melbourne defaults on a fresh load. The mounted dashboard applies palette
changes immediately without animation. F084 gives Settings a Display subview
and evaluates valid edits with the same schedule as saved preferences. Cancel
and leaving Display clear the preview. Apply writes through an appearance-only
route that merges with the latest general preferences under the store lock.
The dashboard adopts the saved snapshot after a successful response. It keeps
the prior saved schedule and the editable preview after a failed write. The
Home clock remains browser-local.

Global active-page state remains backend-authoritative. The rail and Home
shortcuts show implemented pages from the server's ordered registry. Touch
uses the existing REST action and the rail keeps keyboard focus while that
action is pending. Button 1 selects Home. Buttons 2 and 3 traverse the
registered order with wraparound. Page-order configuration remains gated by
F067. Spotify uses the shared subview navigation component for Playing, Lyrics
and Devices. The React dashboard remembers the last Spotify view until reload.
The device list loads when its view opens. All three views use the same playback
snapshot and existing Spotify physical controls. The default mock's Window
Signal track supplies a fixture ID for the original timed text bundled with
React. Lyrics follow the shared snapshot using a monotonic clock and only
advance while playing. While that fixture is open, React refreshes the local
snapshot every five seconds and stops following if timing is 15 seconds old.
Manual scrolling holds the reading position until the user returns to the
current line. Live lyrics access and display rights remain subject to F074.
If a future approved
physical mapping depends on the active subview, define and test a shared
backend contract. New physical mappings
continue through their existing owner gate. The owner reviews individual
layouts and validates readability and touch on the physical device.

## REST and real-time contracts

REST provides snapshots and accepts commands. Successful state changes
return the updated snapshot or HTTP 204 where the command has no response
body. Errors under `/api` use JSON Problem Details where a response body can
be supplied.

| REST surface | Contract |
| --- | --- |
| `GET /api/health`, `GET /api/settings` | Health reports host liveness. Settings separately reports `hardwareProvider` and `isHardwareAvailable`. |
| `GET /api/settings/integrations` | Returns uncached, allowlisted Spotify connection, configuration and loopback availability fields in Development and Production. |
| `GET /api/settings/preferences`, `PUT /api/settings/preferences` | Read or replace validated non-secret preferences. Storage failures are reported only on this route. |
| `GET /api/navigation`, `PUT /api/navigation` | List pages and select a page by `pageId`. Returns the selected page and ordered page list. |
| `GET /api/dashboard/state` | Reads the current dashboard snapshot, with the same shape as the dashboard hub. |
| `/api/playback`, `/api/focus-timer`, `/api/tasks` | Read and change the module state. Request bodies and response fields are documented in the [README](../README.md#playback-api). |
| `/api/simulator/*`, `/api/diagnostics/control-mappings` | Inject logical inputs, set availability, inspect or override RGB, and read effective mappings with the gates above. See the [simulator API](../README.md#hardware-simulator-controls) and [RGB API](../README.md#rgb-output). |

Spotify status reads a local snapshot through the service-specific
`ISpotifyStatusSource` when one is registered. The settings path performs no
provider I/O. A failed source read logs a fixed warning and returns `error`.
Spotify and Settings poll this local endpoint while open so actions taken in a
different browser become visible. The browser fetches integration and hardware
settings independently. With Spotify authorization selected,
the snapshot reports `disconnected` before authorization, `available` with an
unexpired access token and `stale` while an expired access token can be
refreshed. A rejected refresh grant clears the session.

The loopback management page under `/api/integrations/spotify` starts PKCE,
accepts the callback and clears local authorization on disconnect. The
backend serializes exchanges, refreshes and disconnects to keep token
rotation consistent. The injected `IOAuthTokenStore` stores only refresh
credentials. Access tokens stay in process memory. The macOS adapter uses
Keychain generic-password items under `com.smart-desk-dashboard.oauth`.
The provider and a client-ID fingerprint identify each account. The stored
record contains a version and a refresh token. Reads distinguish a missing
item, an invalid record and an unavailable store. Unsupported persistent
stores reject reads, writes and deletes without falling back to process
memory or disk. A backend consumer requests a valid access
token on demand. Platform restrictions remain unverified until owner review.
Hosting request
diagnostics that include query strings are disabled to protect callback codes.
[Spotify integration setup](SPOTIFY_AUTHORIZATION.md)

`scripts/run_dashboard.py` is an owner-operated development launcher. It
starts the simulated backend, waits for health, then starts Vite, filtering
their environments and supervising their process groups. Mock is the default;
Spotify requires an explicit mode and the existing owner configuration.
Native processes share the owner account; environment filtering is not an
isolation boundary. Calendar and Sheets can reuse `IOAuthTokenStore` while
retaining separate OAuth flows and provider namespaces.

SignalR publishes JSON messages over same-origin WebSockets. The official
JavaScript client manages the handshake, framing, keepalive and inactivity
timeout. The dashboard connects with WebSockets and skips negotiation. It
retries every two seconds after a failed start or an established connection
closes. The hubs send current snapshots on connection. Before each start, the
browser resets its revision filter so it can accept state from a restarted
backend. Within a connection it filters stale and duplicate snapshots. The
client runs in the browser bundle and requires no separate runtime service.

A hosted broadcaster delivers dashboard, diagnostic and simulator LED messages
in separate loops. Dashboard and LED delivery each keep one pending refresh
or snapshot. Diagnostic live delivery keeps 128 pending notifications and drops
the oldest notification on overflow. Each loop can have one additional item
in flight. Diagnostics also sends the latest retained history, which can skip
intermediate revisions. These limits apply to network notifications. Input
acceptance, application actions and retained history use the provider and
dispatcher described above. SignalR uses its default transport send timeout
of 10 seconds.

| Hub | Messages |
| --- | --- |
| `/api/dashboard/updates` | `DashboardState` carries `activePageId`, `isHardwareAvailable`, `revision` and `controlRevision`. A changed control revision tells the browser to refresh the active module's REST snapshot. |
| `/api/diagnostics/hardware-events` | Development-only. Sends `DashboardState` on connection, `HardwareEvent` with the logical event and post-dispatch dashboard state, and `HardwareHistory` with a revision and retained events. |
| `/api/simulator/leds/updates` | Development with the simulated provider. `LedOutput` carries `revision`, `leds` and `overriddenLeds`. The REST LED list returns the applied colours as an ordered array. |

Touch navigation uses REST when a WebSocket is interrupted and HTTP is
reachable. Use the [local connection checks](../README.md#diagnose-local-connections)
to diagnose the two paths.

## Verification scope

F033 passed independent backend and frontend builds, backend and frontend
automated tests, loopback backend startup and health, and the 1024 × 600
browser suite. The browser run used simulated hardware and mock playback
and checked production route and UI gating on local hosts. Session results
are in the [progress log](../.agent/progress.md).

Raspberry Pi verification remains future work. It covers touchscreen
operation and display stability, button debouncing, rotary direction and
presses, three physical RGB outputs and reconnection, kiosk and reboot
startup, device resource usage, and network recovery.
