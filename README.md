.venv/bin/python scripts/run_dashboard.py

- Dashboard: http://127.0.0.1:5173
- Backend: http://127.0.0.1:5080
- Spotify authorization: http://127.0.0.1:5080/api/integrations/spotify

# Smart Desk Dashboard

A standalone, touchscreen-enabled personal dashboard powered
by a Raspberry Pi 4.

The project combines full-stack software development, physical
electronics and autonomous AI-assisted development.

Development done using a created autonomous coding harness which is essentially
a stateful, iterative AI agent orchestration system for software development.
Inspired by Anthropic harness https://www.anthropic.com/research/effective-harnesses-for-long-running-agents https://github.com/anthropics/claude-quickstarts/blob/main/autonomous-coding/README.md

## Features

### Initial MVP

- Touchscreen dashboard optimised for 1024 × 600 resolution.
- Five programmable physical buttons.
- Clickable rotary encoder.
- Three individually programmable RGB LEDs.
- Hardware simulator for development without a Raspberry Pi.
- Spotify dashboard with simulated playback data.
- Focus timer and task management.
- Modular dashboard navigation.

### Planned Integrations

- Spotify playback controls and synchronised lyrics,
  subject to authorised API access.
- Google Calendar.
- Weather.
- Fitness and Google Sheets.
- LiftingCast Tracker.
- Investments.

## Technology Stack

| Component | Technology |
|---|---|
| Frontend | React, TypeScript, Vite |
| Backend | C#, ASP.NET Core, .NET 10 |
| Hardware | Raspberry Pi 4, GPIO, I2C |
| Operating System | Raspberry Pi OS 64-bit |
| Persistence | SQLite, where required |
| Agent Orchestration | Python, Codex CLI |
| Version Control | Git |

## Architecture

The backend owns dashboard state, persistence and hardware access. The frontend
renders dashboard modules and uses the same application actions for touch and
simulated controls. See [Architecture](docs/ARCHITECTURE.md) for module
boundaries, configuration and API contracts.

### Hardware contracts

The C# `IHardwareProvider` in `backend/Hardware/` defines asynchronous
initialisation, disposal, an availability snapshot, and an ordered event
stream for one application consumer. Events carry button IDs 1–5 and their
press or release edges, encoder steps in either direction, encoder press
and release, and availability changes. These IDs identify dashboard
controls independently of GPIO assignments.

Each LED command addresses one logical LED (1–3) and carries red, green,
and blue values from 0 to 255. `RgbColor.Off` sets all three channels to
zero. The backend contract tests use an in-memory fake provider.

### Hardware provider configuration

The backend's Development launch profile sets `Hardware__Provider=Simulated`.
When running without a launch profile, set `Hardware__Provider=Simulated`
and select the Development environment to enable the same provider. The
backend selects the provider at startup from its configuration.

Production, and Development with a missing or unrecognised setting, use
an unavailable provider. The dashboard can start without GPIO or I2C, and
`GET /api/health` continues to report backend liveness. The simulator
publishes input and availability events in order. Input and availability
changes share 128 pending slots, with one additional slot reserved for a
disconnect. An event already being dispatched is outside that queue.

### Hardware simulator controls

With the Development launch profile and Vite dev server running, open the
dashboard to see **Hardware simulator** below the preview. Click or activate
**Button 1** through **Button 5** with the keyboard. Each activation sends
an ordered press and release to the simulated provider. Navigation updates
through the existing dashboard connection.

`GET /api/simulator/buttons` returns HTTP 204 when the host exposes button
simulation. Send `POST /api/simulator/buttons` with a JSON body such as
`{"button":3,"edge":"Pressed"}`. Button IDs are integers 1 through 5 and the
case-sensitive edges are `Pressed` and `Released`. Each accepted edge returns
HTTP 204. Invalid input returns HTTP 400. A full queue or disconnected
provider returns HTTP 503 Problem Details with the title “Simulator could
not accept input”. A rejected input is never queued. Retry a rejected
action once capacity or connectivity returns. Both routes return HTTP 404 unless the host runs in
Development with the simulated provider selected. The panel requires Vite's
development server and a successful capability check when the page loads.

Use **Rotate clockwise**, **Rotate counter-clockwise**, or **Press encoder**
in the same panel. Send `POST /api/simulator/encoder` with a JSON body
containing one case-sensitive action, for example `{"action":"Clockwise"}`.
`Clockwise` and `CounterClockwise` each emit one rotation event. `Click`
queues the press and release together in that order and requires two free
slots. The route uses the same HTTP 204, 400, 503, and 404 responses as the
button injection route. Each accepted button edge and encoder detent is
dispatched once in FIFO order, including consecutive encoder detents.

The panel shows the active dashboard page, its effective control mappings,
and the recent logical events with the newest first. The mappings update
when the page changes. The event list uses the backend's configured history
limit and refreshes from the backend when the connection recovers.

Use **Disconnect simulated hardware** and **Reconnect simulated hardware**
to test recovery. The same controls are available over
`PUT /api/simulator/availability` with `{"isAvailable":false}` or
`{"isAvailable":true}`. A successful request returns HTTP 204 and a state
change queues an availability event through the same provider as the inputs.
Reapplying the current state returns HTTP 204 without a duplicate event.
Invalid payloads return HTTP 400. A transition the provider cannot queue
returns HTTP 503 and can be retried. The route returns HTTP 404 unless the
backend runs in Development with the simulated provider.

While hardware is disconnected, simulator button and encoder requests
return HTTP 503. The dashboard shows the hardware status and touch
navigation remains available. Reconnecting restores simulator input.

### RGB output

Dashboard modules use the shared backend `LedOutput` service to send
commands through `IHardwareProvider`. Each LED starts off. The service
keeps the last successfully applied colour for each LED in memory, even
when the hardware becomes unavailable.

In the Development hardware simulator, select a colour for an LED and use
**Set LED** to apply it. **Turn LED off** overrides an individual LED to
black, and **Turn all LEDs off** overrides all three together. The swatches
and RGB values display applied backend output. An LED with zero on all
channels is shown as **Off**.

An override holds its LED at the selected colour through timer transitions
and simulator reconnects. Application modules continue to request colours
through the shared output service. **Restore application lighting** clears
the overrides and applies the latest requested application colours.
Overrides are held in memory until restored or the backend restarts.
Hardware availability takes precedence.

| Request | Effect |
| --- | --- |
| `GET /api/simulator/leds` | Read the applied colours in LED ID order |
| `PUT /api/simulator/leds/{led}` | Override one LED using JSON such as `{"red":255,"green":64,"blue":0}` |
| `PUT /api/simulator/leds/all-off` | Set all three overrides to off |
| `DELETE /api/simulator/leds/overrides` | Clear the overrides |

LED IDs are integers from 1 to 3 and RGB channels are integers from 0 to
255. Writes return HTTP 204 on success, HTTP 400 for an invalid LED ID or
colour, and HTTP 503 if hardware cannot apply a write. If hardware
disconnects during a multi-LED command, the snapshot reports each write
that succeeded. Retry the command after reconnecting.

SignalR sends a complete `LedOutput` snapshot from
`/api/simulator/leds/updates` on connection and after a colour or override
changes. A snapshot contains the `revision`, `leds` and `overriddenLeds`.
The panel reconnects automatically and reads the current snapshot.
All RGB simulator routes, including the hub and its negotiation route,
exist only in Development with the simulated provider.

### Hardware event processing

The backend starts the event consumer after initialising the provider and
stops it before disposing the provider. The consumer forwards each event
unchanged and in provider order to the application dispatcher. The dispatcher
applies global navigation before notifying event subscribers. Real-time
delivery runs in the background so hardware dispatch and touch REST actions
can proceed while a client is slow or disconnected.

In Development, the dispatcher keeps the latest 100 events in memory by
default, including availability changes. Set `Hardware__EventHistoryCapacity`
to a non-negative integer at startup to change the limit. Zero disables
retention. The oldest entry is dropped when the history fills, and snapshots
are ordered oldest to newest. History is disabled in Production.

### Physical control mappings

Button 1 opens Home, button 2 selects the next page, and button 3 selects
the previous page. These mappings apply on every dashboard page and use the same
backend navigation state as touch. Previous and Next wrap at the ends of the
page list.

| Active page | Button 4 | Button 5 | Encoder clockwise | Encoder counter-clockwise | Encoder press |
| --- | --- | --- | --- | --- | --- |
| Spotify | Previous track | Next track | Raise volume by 5 | Lower volume by 5 | Play or pause |
| Productivity | Unassigned | Unassigned | Add one minute | Subtract one minute | Start, pause, or resume |

The encoder clamps volume to 0–100 and duration to the timer API's valid
range. Duration changes apply while the timer is idle or complete.
Button and encoder releases are recorded as events. Actions run on button
or encoder press, or on each rotation step.

In Development, `GET /api/diagnostics/control-mappings` returns a JSON array
for the active page. Each entry has an `action` string and either a numeric
`button` or an `encoder` value of `Clockwise`, `CounterClockwise`, or
`Press`. The array begins with the three global mappings and includes the
active page's mappings. The route returns HTTP 404 in Production.

### Real-time dashboard updates

The backend uses ASP.NET Core SignalR for server-initiated updates over the
existing same-origin `/api` path. The Vite development proxy forwards both
HTTP and WebSocket traffic to the configured backend. The SignalR server is
part of the ASP.NET Core shared framework.

- Connect to `/api/dashboard/updates` in any environment. The `DashboardState`
  message carries one object, for example
  `{"activePageId":"home","isHardwareAvailable":true,"revision":2,"controlRevision":0}`.
  The hub sends a snapshot on connection and broadcasts another when the page
  changes through touch or hardware, or when the provider reports a change in
  availability. A mapped page input advances both revisions and broadcasts
  another snapshot. When delivery falls behind, the broadcaster keeps a single
  pending refresh and reads the latest state when it can send again. The browser
  uses `controlRevision` to refresh the active Spotify or Productivity page
  from its API.
- `GET /api/dashboard/state` returns the same snapshot with `Cache-Control:
  no-store`. The revision increases with state changes during each backend run
  and resets on restart. The server sends current state on connect without
  replaying missed messages.
- In Development, connect to `/api/diagnostics/hardware-events`. This hub sends
  a `DashboardState` snapshot on connection, then ordered `HardwareEvent`
  messages with two fields, `hardwareEvent` and `dashboard`. The `dashboard`
  field is the state captured after processing that event. The live delivery
  queue keeps up to 128 pending notifications and drops the oldest notification
  when full. The hub sends the current bounded `HardwareHistory` on connection
  and during live delivery, where intermediate revisions can be skipped. This
  message contains a `revision` and an `events` array with the same event shape
  as `hardwareEvent`. Revisions track retained history updates within a backend
  run. With history disabled, the snapshot is
  empty. The route and its negotiation endpoint return HTTP 404 outside
  Development.

The dashboard uses the official `@microsoft/signalr` browser client over
a same-origin WebSocket. It signals interruptions and retries automatically.
On reconnect, the hub sends the current page and hardware availability. For
each connection, the browser discards updates whose revisions are at or below
the last applied revision. Touch navigation continues to use the REST API,
including during a WebSocket interruption when the API is reachable.

| `hardwareEvent.kind` | Other fields |
|---|---|
| `button` | `button` (1–5), `edge` (`Pressed` or `Released`) |
| `encoderButton` | `edge` (`Pressed` or `Released`) |
| `encoderRotation` | `direction` (`Clockwise` or `CounterClockwise`) |
| `availability` | `isAvailable` (boolean) |

## Repository Structure

    smart-desk-dashboard/
    ├── backend/          # ASP.NET Core application
    ├── frontend/         # React application
    ├── tests/            # Automated tests
    ├── docs/             # Project documentation
    ├── scripts/          # Development automation
    ├── .agent/           # Agent prompts and progress
    ├── AGENTS.md         # Engineering instructions
    └── README.md

## Prerequisites

- Git, .NET 10 SDK, Node.js 24 with npm, curl, and a local web browser.
- Python 3.9 or newer for the browser suite and the autonomous harness.
- Package registry access or locally cached packages for first-time restore.
  The browser suite also needs Playwright Chromium or installed Google Chrome.

The local simulator uses mock playback. Raspberry Pi hardware, a Spotify
account, and Codex authentication are unnecessary for this workflow. See
[Autonomous Development](#autonomous-development) for Codex setup.

Run `dotnet --version`, `node --version`, `npm --version`, and, for browser
tests, `python3 --version` to check your toolchain.

## Autonomous Development

The harness selects one eligible feature per Codex session, skips missing
prerequisites and independently verifies the result in a fresh checkout.
Native macOS is the default and uses the local Codex CLI, .NET, Node and
`.venv`. Start with fixture-only calendar work after reviewing and committing
the harness. Pass `--autocommit` when you want the harness to checkpoint
verified work or continue across multiple features.

```sh
python3 scripts/autonomous_agent.py --mode native --status
python3 scripts/autonomous_agent.py --mode native --dry-run --milestone calendar
python3 scripts/autonomous_agent.py --mode native --feature F046
# Optional: opt in to screened, private, unverified source retention
python3 scripts/autonomous_agent.py --mode native --feature F046 --retain-failed-candidate --output verbose
# Optional Docker runner for isolated verification and Linux ARM64 checks
python3 scripts/autonomous_agent.py --mode isolated --check-isolation
```

Implementation and verification require a clean committed checkout. Native
runs filter inherited credentials and use synthetic integrations, but share
the owner account. Confidential credentials and live services require
separate protected owner execution. Live acceptance requires owner evidence
and independent regressions from the probed isolated runner. See the setup,
commands and security limits in the [harness reference](docs/AUTONOMOUS_HARNESS.md)
and [integration guide](docs/INTEGRATION_SETUP.md).

Coding and verification stream timestamped, allowlisted events and heartbeats,
plus short screened progress updates from the coding agent.
Use `--output verbose`, `--output json` or `--output quiet` for other
presentations. Other free-form model and command output is suppressed when it
cannot be safely classified. Failures retain only private metadata by default,
not recoverable source; `--no-retain-failed-candidate` disables even that.
Explicit source retention is screened but cannot guarantee the absence of
unknown secrets. Retained work is never automatically imported.

## Running the Application

From the repository root, start the simulated dashboard and frontend together:

```sh
.venv/bin/python scripts/run_dashboard.py
```

From outside the repository, use the absolute path to the script and Python
interpreter. Open <http://127.0.0.1:5173/>. Ctrl+C or SIGTERM stops both
managed process groups. The launcher checks ports 5080 and 5173 and does not
stop other processes. Install the documented prerequisites first; the launcher
does not install packages.

On macOS, after reviewing the Keychain design and preparing the existing
owner configuration, explicitly select Spotify:

```sh
.venv/bin/python scripts/run_dashboard.py --mode spotify
```

Authorize at <http://127.0.0.1:5080/api/integrations/spotify>. The backend
stores the refresh credential in macOS Keychain and attempts to restore the
session after restart. Keychain access and live restart behavior still require
the owner's separate verification; synthetic tests do not establish platform
protection. Persistent authorization is unavailable on Linux until its
storage mechanism is approved. Mock mode remains available.
[Spotify setup and verification](docs/SPOTIFY_AUTHORIZATION.md)

### Clean-checkout simulator walkthrough

Use two terminals, both starting at the repository root. In the first,
start the backend with a disposable task directory:

```sh
task_data=$(mktemp -d)
dotnet run --project backend/SmartDeskDashboard.Api.csproj --launch-profile Development -- --Tasks:DataDirectory "$task_data"
```

Wait for `Now listening on: http://127.0.0.1:5080`. The Development profile
sets the environment and selects the simulated hardware provider. In the
second terminal, check backend health, install the locked frontend
dependencies and start Vite:

```sh
curl -i http://127.0.0.1:5080/api/health
cd frontend
npm ci
npm run dev
```

Expect HTTP 200 and `{"status":"healthy"}`. Open
`http://127.0.0.1:5173/`, confirm Home shows **Backend: healthy** and
**Hardware: available**, then scroll below the dashboard preview to
**Hardware simulator**.

1. Press **Button 2** to open Spotify. **Button 5** changes the fixture from
   **Window Signal** to **Paper Antenna**, and **Button 4** returns to
   **Window Signal**. Rotate clockwise and counter-clockwise to go from
   50% to 55% and back. Press the encoder twice to play and pause.
2. Press **Button 2** to open Productivity. Set **Duration (seconds)** to
   `30` and select **Set duration**. Press the encoder to start and check
   that LED 3 turns blue. Press it again before the countdown ends and
   check for amber. Press again to resume, then wait for green when the
   session completes. Select **Reset** to turn LED 3 off.
3. Use **Set LED** with a different colour on each LED and compare the
   swatches and RGB values. Try **Turn all LEDs off**, then **Restore
   application lighting** to clear the overrides. Press **Button 3** to
   return to Spotify and **Button 1** to return to Home.
4. Disconnect simulated hardware, use a Home shortcut to confirm touch
   navigation still works, then reconnect and try a simulator button again.

Press Ctrl+C in each server terminal to stop it. For a second run with the
same tasks, reuse the first terminal's `$task_data`. To start with an empty
task list, run the backend setup again to create a fresh directory. See
[Local task API](#local-task-api) to reset or preserve an existing task store.

### Diagnose local connections

| Symptom | Check |
| --- | --- |
| Backend fails to start | Read the backend terminal output. For an occupied port, use the override below. |
| Backend health or navigation is unavailable | Run `curl -i http://127.0.0.1:5080/api/health` and `curl -i http://127.0.0.1:5173/api/health`. If only the first works, check the Vite proxy target and restart Vite after changing it. Use the actual ports if overridden. |
| The simulator panel is missing | Check `curl -i http://127.0.0.1:5173/api/simulator/buttons` for HTTP 204. A 404 points to the backend environment or provider. Verify the Development launch profile and restart with Vite's `npm run dev`. Reload after backend health is available because the capability probe runs when the page mounts. |
| Dashboard updates are interrupted while HTTP works | In browser DevTools, check **Network → WS** for `/api/dashboard/updates` with HTTP 101 and incoming `DashboardState` messages. Verify the proxy forwards WebSocket upgrades to the same backend as REST. Check the backend logs for connection errors. Touch can still use REST, and the socket retries automatically. |
| Simulator inputs return HTTP 503 | Check whether hardware was disconnected. Reconnect with the simulator control. If the provider's queue is temporarily full, wait for pending events to drain, then retry. |
| RGB values appear stuck | Check hardware availability and the override labels. Reconnect if needed and select **Restore application lighting** to resume timer-driven output. |

To change the backend port while retaining the disposable store, run this
from the first terminal after stopping the backend:

```sh
dotnet run --project backend/SmartDeskDashboard.Api.csproj --launch-profile Development -- --urls http://127.0.0.1:5081 --Tasks:DataDirectory "$task_data"
```

Point Vite to the new backend from `frontend/`. This example also changes
the frontend port to 5174. Drop `-- --port 5174` to keep 5173.

```sh
BACKEND_URL=http://127.0.0.1:5081 npm run dev -- --port 5174
```

### Additional dashboard checks

The development server centres a 1024 × 600 dashboard preview when the
browser viewport is large enough. At exactly 1024 × 600, the dashboard fills
the viewport. Production builds use the full viewport. To check the layout,
use the browser's responsive mode at 1024 × 600, then at 1280 × 800. Confirm
that all four navigation buttons fit in the bottom rail and that the content
scrolls above it. Scroll the document below the preview to reach the
simulator if needed. Tap each navigation button and check that the selected
indicator and page change together.

Home shows the date and a live clock using the browser's locale and timezone.
The Spotify, Productivity and Device Settings shortcuts use the same touch
navigation as the app rail. Home displays backend health and hardware availability
separately. At 1024 × 600, disconnect the simulated hardware and check that the
clock, status and all three shortcuts remain visible and the shortcuts still work.

The Home shortcuts show the current mock track, artist and play state under
**Spotify**, and open and completed local task counts under **Productivity**.
Home reads both summaries when opened, and refreshes playback when the current
track ends or dashboard control updates arrive. At 1024 × 600, check that both
summaries, the clock, and device status are visible together without scrolling
the preview. The development simulator remains below the preview.

Open **Spotify** at 1024 × 600 to check the fixture artwork, track details,
progress, device and volume. Tap **Play** and **Pause** to check that the
position advances and then holds. **Previous** and **Next** switch fixtures,
and the volume buttons adjust the level in five-point steps. **Paper Antenna**
shows the artwork fallback. If playback is unavailable, **Retry** reloads the
current state and the app rail remains available.

Open **Productivity** at 1024 × 600 and check that the **Focus** countdown
and controls fit alongside today's priorities and the next event from Calendar.
Home also shows today's priority count alongside its
existing task and calendar summaries. Adjust **Duration (seconds)** with the
one-minute buttons or enter a positive whole number, then tap **Set duration**. Tap
**Start**, **Pause**, **Resume**, and **Reset** to check that the countdown
runs, holds, continues, and restores the configured duration. For a quick
completion check, set a short duration, start it, and open another page.
Return to Productivity after the deadline to see **Focus session complete**.
The page reads the timer once per second while it is running on screen and
refreshes its state when opened. If a request fails, **Retry** reads the
current state. A backend restart resets the timer to its default idle
session. Daily priorities persist with the local tasks.

The **Tasks** tab shows your saved tasks and their overall completion. Enter a task
title and tap **Add task**. Tap **Complete** to mark it done or **Remove** to
delete it. Completed tasks stay visible until removed. If adding a task fails,
the title stays in the field and **Retry** attempts the save again. Reload the
dashboard and reopen **Productivity** to see the saved list.

At 1024 × 600, fill the task list and priority cards, then scroll to the last
item. The tabs and app rail stay reachable. Use the tabs or swipe horizontally
on non-interactive content to move among Focus, Tasks and Priorities. The
encoder keeps its Focus actions on all three tabs.

### Dashboard navigation

The backend starts on Home and keeps one active page in memory for the
dashboard. The order is Home, Spotify, Productivity, Device Settings.
The Previous action wraps from Home to Device Settings. The Next action wraps
from Device Settings to Home. The Home action returns to Home from any page.
Reloading the browser reads the current backend selection. Restarting the
backend resets it to Home.

`GET /api/navigation` returns the current snapshot. To select a page, send
`PUT /api/navigation` with a JSON body such as `{"pageId":"spotify"}`.
Both successful requests return `activePageId` and the ordered `pages` array,
whose entries contain `id` and `label`. Page IDs are case-sensitive. An unknown
ID returns HTTP 400 Problem Details and preserves the active page.
The navigation buttons and page content reflect the returned snapshot.

### Playback API

Development and Production both default to the local mock provider. Set
`Playback__Provider=Mock` or pass `--Playback:Provider Mock` to select it
explicitly. It starts paused on **Window Signal** at 50% volume. State is
shared by clients and resets when the backend restarts. The fixtures use
fictional metadata and bundled artwork and require no Spotify account or
audio files.

In the Spotify dashboard, tap **Playing** or **Devices**, or swipe left or
right on non-interactive content. With keyboard focus on a tab, use Left
and Right or Home and End to select a view. The dashboard remembers the
selected view until reload. Device selection requires a provider with
available playback devices.

Authorized Spotify playback and device controls are available with the
backend `Playback__Provider=Spotify` setting. See provider setup, device
selection and error behavior in the [Spotify integration setup](docs/SPOTIFY_AUTHORIZATION.md#spotify-playback-reads).

| Request | Effect |
| --- | --- |
| `GET /api/playback` | Read the current playback snapshot. |
| `POST /api/playback/play` | Start or resume the current track. |
| `POST /api/playback/pause` | Pause at the current position. |
| `POST /api/playback/next` | Select the next fixture track. |
| `POST /api/playback/previous` | Select the previous fixture track. |
| `PUT /api/playback/volume` | Set the volume with a JSON body such as `{"volume":65}`. |

Each successful request returns HTTP 200 with `track`, `progressMs`,
`isPlaying`, `volume`, and `device`. A track contains `title`, `artist`,
`album`, `artworkUrl`, and `durationMs`. The artwork URL is same-origin
when present and null for a track with missing artwork. The idle fixture
has null track and device values, zero progress, and `isPlaying: false`.

Progress advances while playing and stops at the duration. Playing a
finished track restarts it from zero. Next and previous wrap around the
fixture list, reset progress to zero, and preserve the play/pause state.
Volume is an integer from 0 through 100 inclusive. Invalid volume inputs
and unknown action names return HTTP 400 Problem Details.

Use `Playback__Provider=Unavailable` to exercise the unavailable state.
An unrecognized selection also uses the unavailable provider. Playback reads
and valid actions return HTTP 503 Problem Details when the provider is
unavailable. Spotify has additional action-specific problem responses. A simulator input returning HTTP 204
was accepted into the hardware queue. A failed playback action is processed
once, and the consumer continues with subsequent input. Health, navigation,
the timer and tasks remain available.

### Focus timer API

The backend shares one local focus timer across clients and dashboard pages
in Development and Production. It starts idle with a 25-minute duration.
Restarting the backend restores that initial state.

| Request | Effect |
| --- | --- |
| `GET /api/focus-timer` | Read the current timer snapshot. |
| `PUT /api/focus-timer/duration` | Set the duration with a JSON body such as `{"durationSeconds":1500}`. |
| `POST /api/focus-timer/start` | Start a new session from Idle or Completed. |
| `POST /api/focus-timer/pause` | Freeze the remaining time of a running session. |
| `POST /api/focus-timer/resume` | Continue the paused session. |
| `POST /api/focus-timer/reset` | Return to Idle with the configured duration restored. |

Successful requests return HTTP 200 with `sessionId`, `status`,
`durationSeconds`, and `remainingMs`. Status is `Idle`, `Running`, `Paused`,
or `Completed`. The session ID starts at zero and advances on each start.
It stays the same across reads, pause, resume and reset. Actions that do
not apply to the current status return the current snapshot.

Duration must be a positive 32-bit integer in seconds. Invalid inputs and
unknown actions return HTTP 400 Problem Details. A duration change returns
HTTP 409 during a running or paused session. Changing the duration while
idle or completed returns the timer to Idle.

The timer uses the backend's monotonic clock. It excludes paused time
and stops at zero. The backend emits one in-process `SessionCompleted`
event with the completed snapshot for each session that reaches zero,
even when no client reads it. HTTP reads continue to show Completed until
start, reset, or a duration change.

### Focus timer lighting

The focus timer uses LED 3 for a steady indication through the shared RGB
output. It leaves LEDs 1 and 2 available for other output. The indication
follows the backend timer across pages and reflects both touch and encoder
actions.

| Timer state | LED 3 | RGB |
| --- | --- | --- |
| Running | Blue | `(0, 96, 255)` |
| Paused | Amber | `(255, 160, 0)` |
| Completed | Green | `(0, 255, 64)` |
| Idle | Clears the timer indication | `(0, 0, 0)` |

Device availability takes precedence over timer lighting. While the provider
is unavailable, the timer keeps working and the simulator labels its colours
as the last applied output. On recovery the service applies the current
timer colour or clears the previous timer indication if the timer is idle.
Completion appears even if no client is reading the timer. Only LED 3 is
used by the focus timer, so all three LEDs start off and LEDs 1 and 2 stay
off unless another output is applied. If LED 3 has an override, restore
application lighting to see the latest timer colour.

### Local task API

The backend stores tasks locally in Development and Production. Each task
has an `id` (UUID), a `title`, and an `isCompleted` flag.

| Request | Result |
| --- | --- |
| `GET /api/tasks` | HTTP 200 with all tasks in creation order, including completed tasks. |
| `POST /api/tasks` | Accepts a body such as `{"title":"Water the plants"}`. Trims the title and returns the new incomplete task with HTTP 201. |
| `PUT /api/tasks/{id}/complete` | Returns the completed task with HTTP 200. Repeating the request succeeds with the same task. |
| `DELETE /api/tasks/{id}` | Removes the task and returns HTTP 204. |

Missing or blank titles return HTTP 400 Problem Details. Completing or removing
an unknown task returns HTTP 404 Problem Details when the store is readable.

Tasks survive backend restarts in `tasks.json` under the current user's local
application data directory, in the `SmartDeskDashboard` subdirectory. Set
`Tasks__DataDirectory` or pass `--Tasks:DataDirectory /absolute/path` to use a
different directory. Relative paths resolve from the backend content root.
The backend creates the directory on the first save. Run one backend instance
per task directory, and use a separate directory for test data. Task API
integration tests use temporary directories that they remove after each test.

To clear a task store, remove tasks in the UI, or stop the backend and move
`tasks.json` out of the configured store to keep a backup. Restarting with
that directory now shows an empty list. Stop the backend before restoring
the backup. For a disposable walkthrough directory, stop the backend and
remove its `tasks.json` when you no longer need the sample tasks. A backend
restart resets navigation, mock playback, focus timer and LED overrides.

#### Daily priorities

In Productivity, open **Priorities**, choose an open task and select **Add
priority**. A task completed in **Tasks** remains on today's priority list until
it is removed or the day changes. **Remove priority** leaves the task and its
completion state in the task list. Priorities use the Melbourne calendar date
and reset at Melbourne midnight. The list refreshes as the day changes while
the Priorities view is open.

| Request | Result |
| --- | --- |
| `GET /api/tasks/priorities` | HTTP 200 with the Melbourne `date`, `refreshAfterMs` until the next date, `priorities`, and open `availableTasks`. |
| `PUT /api/tasks/priorities/{date}/{id}` | Assigns an open task for that date and returns the updated list with HTTP 200. |
| `DELETE /api/tasks/priorities/{date}/{id}` | Clears the assignment for that date and returns the updated list with HTTP 200. |

Use the date from the latest response in `YYYY-MM-DD` form. A date that has
rolled over or an attempt to newly assign a completed task returns HTTP 409.
An unknown task returns HTTP 404. Repeating an assignment or removal for the
same task and date succeeds with the current list.

Assignments are stored as an optional `priorityDate` on the task in
`tasks.json` and can appear in task API responses. Existing task files without
that field remain readable. The same store and backup procedure apply to tasks
and priorities.

#### Recover corrupted task storage

A missing `tasks.json` starts an empty task list. If the file contains malformed
JSON or invalid task data, every task operation that reads it returns HTTP 503
with `Content-Type: application/problem+json` and `Cache-Control: no-store`.
The response contains `type: urn:smart-desk-dashboard:problem:task-storage-corrupted`,
`title: Task storage is corrupted`, `status: 503`, and recovery instructions in
`detail`. The backend preserves the file bytes. Playback, the focus timer and
navigation can still be used.

1. Stop the backend. Locate the active `tasks.json` using the data directory
   described above.
2. Make a byte-for-byte copy before editing or replacing anything. From that
   directory, run the following commands with a new backup filename and
   proceed once `cmp` succeeds.

   ```sh
   cp -i tasks.json tasks.corrupted.backup.json && cmp tasks.json tasks.corrupted.backup.json
   ```

3. Repair a working copy of the file or copy a known-good backup to a working
   file. A valid store is a JSON array of task objects with a nonzero UUID
   `id`, a nonblank string `title`, and a boolean `isCompleted`. Preserve
   the original IDs and completion flags for tasks you recover. Place the
   repaired file or restored copy at `tasks.json` and keep the verified
   corrupted backup untouched.
4. Restart the backend with the same data directory. Tap **Retry** in the
   Productivity task panel and check that the restored tasks appear.

### Device Settings

Open **Device Settings** to see the active hardware provider, connection
state, and display timezone. The timezone comes from the browser, which
also supplies the timezone for the Home clock.

`GET /api/settings` returns only `hardwareProvider` (`simulated` or
`unavailable`) and `isHardwareAvailable` (boolean), with
`Cache-Control: no-store`. Provider selection uses the existing backend
startup configuration. The settings route accepts only GET.

With the simulator running, use **Disconnect simulated hardware** and
**Reconnect simulated hardware** while the page is open. The connection
state updates live and the provider remains **Simulated**.

The **Integrations** panel refreshes Spotify connection status while Device
Settings is open. **Refresh integration status** triggers an immediate read.
When configured, **Connect Spotify** or **Disconnect Spotify** opens the
loopback confirmation page.

`GET /api/settings/integrations` is read-only and uses
`Cache-Control: no-store`. The response includes `spotifyAuthorization`
(`disabled`, `not-configured`, or `configured`), `spotifyPlaybackSelected`
(boolean), and `spotifyLoopbackAvailable` (boolean). The `spotify` field
reports the connection state.

| Value | Meaning |
| --- | --- |
| `disconnected` | The integration is disabled or has no active connection. |
| `configured` | The integration is enabled and connection status has yet to be reported. |
| `loading` | The integration is obtaining its first result. |
| `available` | The integration reports current data. |
| `stale` | The integration reports last-known data that is out of date. |
| `error` | The integration or its status source reported a failure. |

Spotify status defaults to **Disconnected**. For local status testing, set
`Spotify__Enabled=true` or pass `--Spotify:Enabled true` at startup to see
**Configured**. This switch controls the status surface only. Mock playback
continues to use its own provider selection. To enable the backend PKCE
authorization flow, see the [Spotify integration setup](docs/SPOTIFY_AUTHORIZATION.md).

#### Dashboard preferences API

`GET /api/settings/preferences` reads local preferences.
`PUT /api/settings/preferences` replaces them and returns the saved values.
Send `location`, `timeZone` and `enabledModules` in the JSON body. Include
`appearance` when saving appearance preferences.
`PUT /api/settings/preferences/appearance` accepts the six appearance fields
directly, preserves the other preferences and returns the saved snapshot.

| Field | Accepted values | Default when the file is absent |
| --- | --- | --- |
| `location` | `null` or a place name of up to 100 characters. Start with a letter and use letters, accents, digits, spaces, periods, commas, apostrophes, hyphens or parentheses. | `null` |
| `timeZone` | An IANA identifier available to the backend, such as `Australia/Melbourne`. | `Australia/Melbourne` |
| `enabledModules` | An array of unique optional module IDs chosen from `spotify` and `productivity`. An empty array is valid. | `["spotify", "productivity"]` |
| `appearance` | An object with the fields below. Omit it to keep the saved appearance. | Automatic, Paper from 07:00, Carbon from 21:00 |

| Appearance field | Accepted values | Default |
| --- | --- | --- |
| `mode` | `automatic` or `fixed` | `automatic` |
| `fixedPalette` | `paper`, `carbon` or `midnight` | `carbon` |
| `dayPalette` | `paper`, `carbon` or `midnight` | `paper` |
| `dayStart` | Local 24-hour time in `HH:mm` format | `07:00` |
| `nightPalette` | `paper`, `carbon` or `midnight` | `carbon` |
| `nightStart` | Local 24-hour time in `HH:mm` format, distinct from `dayStart` | `21:00` |

Supply all six fields when sending `appearance`. Start times use the saved
application `timeZone`, which defaults to `Australia/Melbourne`. The backend
validates the timezone locally. Use fixed mode for a constant palette.

Open **Device Settings → Display** to preview an appearance. Automatic mode
lets you choose separate daytime and nighttime palettes and start times. The
palette buttons switch to fixed mode. The dashboard previews a valid choice
as you edit. **Apply** saves it. **Cancel** or leaving Display discards an
unapplied preview and restores the saved schedule at the current time. If the
start times are invalid, the dashboard shows the saved palette until you
correct them or choose fixed mode. A failed Apply leaves the edit available
for retry or cancellation.

The dashboard reads preferences at
startup, every 30 seconds and when the page becomes visible, then evaluates
automatic mode locally against the configured wall clock. Each start is
inclusive. A day start later than the night start spans midnight. After a
daylight-saving jump, the palette follows the new wall time, including on
each pass through a repeated hour. If preference storage is unavailable,
the open dashboard uses its last valid schedule or the Melbourne defaults
on a fresh load. The Display tab shows the application timezone used by the
schedule. The Home clock and the timezone in the Services tab use the
browser timezone.

Preferences are stored in `preferences.json` in the current user's local
application-data directory under `SmartDeskDashboard`. Set
`Preferences__DataDirectory` or pass `--Preferences:DataDirectory` to select
another directory. Relative paths resolve from the backend content root.
Invalid requests return HTTP 400. The API accepts only the fields listed above.

An existing file with only the original three fields reads with default
appearance and stays intact until a successful save. If the file is malformed
or contains invalid values, the API returns HTTP 503
and preserves the file. Stop the backend, back up `preferences.json`, and
restore a valid copy or move the damaged file aside to use defaults. Restart
the backend and retry. Health, tasks, navigation and playback operate independently of
preference storage.

### API errors

The backend uses `application/problem+json` for request binding failures,
unhandled exceptions and otherwise empty error responses under `/api`.
The response includes `type`, `title` and `status`. Malformed JSON sent to
an endpoint that accepts a JSON body returns HTTP 400. An unexpected exception
returns HTTP 500 with a generic title in both Development and Production.
Exception diagnostics are available in the server logs.

## Build and test

From the repository root, build the backend and run its VSTest unit and
in-process HTTP and SignalR integration tests:

```sh
dotnet build backend/SmartDeskDashboard.Api.csproj
dotnet test tests/SmartDeskDashboard.Api.Tests/SmartDeskDashboard.Api.Tests.csproj
```

The backend tests need loopback socket access. They select their own ports
and start their own hosts. The first restore may download packages from NuGet.

Build the frontend and run its Node component tests from the repository root:

```sh
(cd frontend && npm ci && npm run build && npm test)
```

The build type-checks the frontend and writes static assets to
`frontend/dist/`.

### Production frontend hosting

After building the frontend, start the Production host from the checkout:

```sh
dotnet run --project backend/SmartDeskDashboard.Api.csproj --no-launch-profile -- --environment Production --urls http://127.0.0.1:5081
```

Open `http://127.0.0.1:5081/`. ASP.NET Core serves the built frontend, REST
and SignalR on the same origin. Reloading a client path such as
`/dashboard/verification-route` loads the dashboard. Its active page still
comes from the backend. Unknown API paths return JSON problem responses,
and missing static assets return HTTP 404. Production disables the
simulator and developer diagnostics, even if simulated hardware is
configured.

To publish a local copy, build the frontend first, then run:

```sh
dotnet publish backend/SmartDeskDashboard.Api.csproj -c Release -o /tmp/smart-desk-dashboard-publish
(cd /tmp/smart-desk-dashboard-publish && dotnet SmartDeskDashboard.Api.dll --environment Production --urls http://127.0.0.1:5081)
```

The publish output includes the existing frontend build in `wwwroot/`.
Run the published host from its output directory with the ASP.NET Core
10 runtime. Node.js is needed only to build the frontend. Development
continues to use the Vite proxy, including WebSocket upgrades.

### Browser end-to-end suite

From the repository root, create the local Python environment and install
the test requirements and browser:

```sh
python3 -m venv .venv
.venv/bin/python -m pip install -r requirements.txt
.venv/bin/python -m playwright install chromium
(cd frontend && npm run test:e2e)
```

Run the frontend install above before the browser suite. The browser command
uses `.venv` directly and requires headless browser and loopback socket access.
If bundled Chromium is absent, the runner tries installed Google Chrome.
Set `E2E_CHROME_PATH` to use a specific Chromium executable.

The suite starts temporary Development hosts at 1024 × 600 and verifies touch
navigation, simulated inputs, focus completion, RGB, simulated disconnect
and recovery, and layout. It keeps the browser open through a WebSocket
interruption and a backend restart, then checks fresh dashboard and simulator
state, one volume step per encoder input, persisted tasks, and the focus timer
reset to Ready with its default 25-minute duration. The Production check
uses ASP.NET Core to load the built app at the root and a client path,
exercise same-origin REST and SignalR, and verify simulator and diagnostics
gating. The suite manages its own ports, task directories and cleanup.
These checks exercise simulated hardware and mock playback. Raspberry Pi
verification is tracked separately in [Architecture](docs/ARCHITECTURE.md#verification-scope).

### Independent feature verification

From the repository root:

```bash
.venv/bin/python scripts/verification.py --feature F034
```

Independent verification runs without invoking Codex and does not consume AI tokens.

### Browser checks for navigation and RGB diagnostics

Use the same Python setup as the end-to-end suite. Start a fresh
Development backend and Vite server as above. Build the frontend using the
commands above, then start the Production host on a separate loopback port
with disposable application data:

```sh
test_data=$(mktemp -d)
dotnet run --project backend/SmartDeskDashboard.Api.csproj --no-launch-profile -- --environment Production --urls http://127.0.0.1:5081 --Tasks:DataDirectory "$test_data" --Preferences:DataDirectory "$test_data"
```

Run the targeted regression checks from the repository root:

```sh
.venv/bin/python tests/browser/test_simulator_refinements.py http://127.0.0.1:5173 http://127.0.0.1:5081
```

Use `--chrome /path/to/chrome` to use an installed browser instead of the
Playwright Chromium runtime.

## Documentation

- [Project specification](docs/PROJECT_SPEC.md)
- [Architecture and verification scope](docs/ARCHITECTURE.md)
- [Engineering instructions](AGENTS.md)
- [Initializer prompt](.agent/prompts/initializer.md)
- [Coding prompt](.agent/prompts/coding.md)

The initializer will also generate:

- .agent/feature_list.json — development backlog.
- .agent/progress.md — session history and implementation progress.

## Development Principles

- Implement one feature at a time.
- Test before marking features complete.
- Keep hardware access abstracted.
- Prioritise simulated development before physical testing.
- Keep credentials out of source control.
- Review autonomous changes before committing.
- Document architectural decisions.

## Project Status

The simulated software MVP (F001–F034) and F035–F044 are complete. Later
integration, appearance, design and deployment work remains in the backlog.
Hardware procurement is complete and physical assembly is pending.

This is a personal engineering and learning project.

## Product design

The [product design directory](docs/design/README.md) records the approved
general visual direction, current version, remaining screen approvals,
[appearance preferences](docs/design/modules/settings.md) and
[module specifications](docs/design/modules/). The mockups are visual
references with synthetic data, not a functional dashboard.

Open the screen mockup gallery:

    open docs/design/mockups/index.html

Select a screen and theme in the gallery, or open
`docs/design/mockups/index.html?screen=settings-display`. For a user-facing
feature, agents first consult the design README, system, interaction
guidelines, applicable module and screen references, then record deviations
and independent 1024 × 600 checks. Coding agents view the committed
[reference PNGs](docs/design/README.md#reference-screenshots) rather than
launching a browser. The overall direction is approved, not
every screen layout. The dashboard applies saved appearance preferences
and schedules palette changes automatically. Settings controls are planned. See the
[design-aware harness workflow](docs/AUTONOMOUS_HARNESS.md#design-aware-workflow).

Review and commit the design package before a future autonomous run: disposable
checkouts use committed files only. This planning session does not commit it.
