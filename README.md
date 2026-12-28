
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

The application uses a modular monolith architecture with
a dedicated hardware abstraction layer.

The simulated and physical hardware providers share the
same application contracts, allowing development and
testing on macOS before deployment to the Raspberry Pi.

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
publishes input and availability events in order. If its queue fills,
it rejects new input until the consumer catches up.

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
HTTP 204. Invalid input returns HTTP 400. A provider that cannot accept input
returns HTTP 503. Both routes return HTTP 404 unless the host runs in
Development with the simulated provider selected. The panel requires Vite's
development server and a successful capability check when the page loads.

Use **Rotate clockwise**, **Rotate counter-clockwise**, or **Press encoder**
in the same panel. Send `POST /api/simulator/encoder` with a JSON body
containing one case-sensitive action, for example `{"action":"Clockwise"}`.
`Clockwise` and `CounterClockwise` each emit one rotation event. `Click`
queues the press and release together in that order. The route uses the
same HTTP 204, 400, 503, and 404 responses as the button injection route.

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
applies global navigation before notifying event subscribers.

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
  another snapshot. The browser uses `controlRevision` to refresh the active
  Spotify or Productivity page from its API.
- `GET /api/dashboard/state` returns the same snapshot with `Cache-Control:
  no-store`. The revision increases with state changes during each backend run
  and resets on restart. The server sends current state on connect without
  replaying missed messages.
- In Development, connect to `/api/diagnostics/hardware-events`. This hub sends
  a `DashboardState` snapshot on connection, then ordered `HardwareEvent`
  messages with two fields, `hardwareEvent` and `dashboard`. The `dashboard`
  field is the state captured after processing that event. It also sends a
  `HardwareHistory` message on each connection and when retained history
  changes. This message contains a `revision` and an `events` array with
  the same event shape as `hardwareEvent`. Revisions track retained history
  updates within a backend run. With history disabled, the snapshot is
  empty. The route and its negotiation endpoint return HTTP 404 outside
  Development.

The dashboard browser uses the hub's JSON protocol over a same-origin
WebSocket. It signals interruptions and retries automatically. On reconnect,
the hub sends the current page and hardware availability. For each connection,
the browser discards updates whose revisions are at or below the last applied
revision. Touch navigation continues to use the REST API, including during a
WebSocket interruption when the API is reachable.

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

- .NET SDK 10
- Node.js 24
- npm
- Python 3.9+
- Git
- Codex CLI (for autonomous development only)
- ChatGPT account with Codex access

Physical Raspberry Pi hardware is not required for
simulated development.

Verify installed tools:

    dotnet --version
    node --version
    npm --version
    python3 --version
    git --version

## Autonomous Development

The project uses a two-agent development workflow:

1. Initializer agent: generates the feature backlog,
   dependencies and acceptance criteria.
2. Coding agent: implements and verifies one feature
   per session.

Progress persists between sessions through Git,
feature_list.json and progress.md.

### Install Codex CLI

    npm install -g @openai/codex

### Authenticate

    codex login
    codex login status

### Verify Codex

    codex exec -m gpt-6.2-sol --effort medium \
      -c 'approval_policy="never"' \
      "Confirm that Codex is working."

### Verify the Python Harness

    python3 -m py_compile scripts/autonomous_agent.py
    python3 scripts/autonomous_agent.py --help

No additional Python packages are required.

### Initialise the Feature Backlog

    python3 scripts/autonomous_agent.py --init

Run this only once.

Review the generated files:

- .agent/feature_list.json
- .agent/progress.md

Commit the reviewed development plan before continuing.

### Implement One Feature

    python3 scripts/autonomous_agent.py

### Implement Multiple Features

    python3 scripts/autonomous_agent.py --max-iterations 3

### Configure Model and Reasoning

    python3 scripts/autonomous_agent.py \
      --model gpt-6.2-sol \
      --effort high \
      --max-iterations 1

### Configure Session Timeout

    python3 scripts/autonomous_agent.py --timeout 3600

### Harness Arguments

| Argument | Default | Description |
|---|---|---|
| --init | Off | Generate initial development plan |
| --max-iterations | 1 | Maximum coding sessions |
| --model | gpt-6.2-sol | Codex model |
| --effort | medium | Reasoning effort |
| --timeout | 1800 | Session timeout in seconds |

Press Ctrl+C to interrupt execution.

Review any partial changes before restarting.

## Version Control

The harness requires a clean, committed working tree
before starting a new run.

Review changes after each run:

    git status
    git diff
    git diff --stat

After verifying the changes:

    git add .
    git commit -m "Describe implemented feature"

The agent does not automatically commit or push changes.

## Running the Application

### Frontend

With Node.js 24 and npm installed, run these commands from the repository root:

```sh
cd frontend
npm ci
npm run dev
```

Start the backend in a separate terminal using the commands below. Open
`http://127.0.0.1:5173/` and confirm the dashboard displays **Backend: healthy**.
In the browser's Network panel, `GET /api/health` should return HTTP 200 from
the Vite origin. Vite forwards `/api` requests to `http://127.0.0.1:5080`, so
the browser can use a same-origin request without CORS configuration.

If the frontend port is in use, run `npm run dev -- --port 5174` and open
`http://127.0.0.1:5174/`. If the backend port is in use, start it from the
repository root on another loopback port:

```sh
dotnet run --project backend/SmartDeskDashboard.Api.csproj --launch-profile Development -- --urls http://127.0.0.1:5081
```

Point the Vite proxy to that URL from `frontend/`:

```sh
BACKEND_URL=http://127.0.0.1:5081 npm run dev
```

Press Ctrl+C in each terminal to stop its server.

The development server centres a 1024 × 600 dashboard preview when the
browser viewport is large enough. At exactly 1024 × 600, the dashboard fills
the viewport. Production builds use the full viewport. To check the layout,
use the browser's responsive mode at 1024 × 600, then at 1280 × 800. Confirm
that all four navigation buttons and the page stay within the dashboard
surface. Scroll below the preview to reach the simulator if needed. Tap each
navigation button and check that
the selected indicator and page change together.

Home shows the date and a live clock using the browser's locale and timezone.
The Spotify, Productivity and Device Settings shortcuts use the same touch
navigation as the sidebar. Home displays backend health and hardware availability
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
current state and the sidebar remains available.

Open **Productivity** at 1024 × 600 and check that the countdown and all
controls fit on screen. Adjust **Duration (seconds)** with the one-minute
buttons or enter a positive whole number, then tap **Set duration**. Tap
**Start**, **Pause**, **Resume**, and **Reset** to check that the countdown
runs, holds, continues, and restores the configured duration. For a quick
completion check, set a short duration, start it, and open another page.
Return to Productivity after the deadline to see **Focus session complete**.
The page reads the timer once per second while it is running on screen and
refreshes its state when opened. If a request fails, **Retry** reads the
current state.

The **Tasks** panel on **Productivity** shows your saved tasks. Enter a task
title and tap **Add task**. Tap **Complete** to mark it done or **Remove** to
delete it. Completed tasks stay visible until removed. If adding a task fails,
the title stays in the field and **Retry** attempts the save again. Reload the
dashboard and reopen **Productivity** to see the saved list.

At 1024 × 600, add enough tasks to fill the list, then scroll to the last one.
Check that the sidebar and focus timer controls stay reachable while the list
scrolls.

From `frontend/`, create a production build:

```sh
npm run build
```

The build checks TypeScript before writing the static assets to `frontend/dist/`.
When hosting those assets, serve `/api` on the same origin. The Vite proxy is
configured for the development server.

If the health check fails, the dashboard displays **Backend health unavailable.**
Select **Retry** to request the health status again. Dashboard modules can use
the shared loading, empty and error components in `frontend/src/DashboardStates.tsx`.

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

### Mock playback API

The backend provides the same local mock playback in Development and
Production. It starts paused on **Window Signal** at 50% volume. State is
shared by clients and resets when the backend restarts. The fixtures use
fictional metadata and bundled artwork and require no Spotify account or
audio files.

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
an unknown task returns HTTP 404 Problem Details.

Tasks survive backend restarts in `tasks.json` under the current user's local
application data directory, in the `SmartDeskDashboard` subdirectory. Set
`Tasks__DataDirectory` or pass `--Tasks:DataDirectory /absolute/path` to use a
different directory. Relative paths resolve from the backend content root.
The backend creates the directory on the first save. Run one backend instance
per task directory, and use a separate directory for test data. Task API
integration tests use temporary directories that they remove after each test.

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

### Frontend tests

From `frontend/`, after `npm ci`, run:

```sh
npm test
```

Node's test runner runs `*.test.mjs` files once and exits with a nonzero status
if a test fails. The component tests use React DOM with Domino and load app TSX
through Vite in middleware mode. They need no running server or browser.
Use the test context's `mock.method(globalThis, 'fetch', ...)` to return a
controlled API response. The runner restores the mock after the test.

### Backend

Install the .NET 10 SDK and run these commands from the repository root:

```sh
dotnet build backend/SmartDeskDashboard.Api.csproj
dotnet run --project backend/SmartDeskDashboard.Api.csproj --launch-profile Development
```

The development profile listens on `http://127.0.0.1:5080`. Startup is
confirmed when the terminal prints `Now listening on: http://127.0.0.1:5080`.
Send a liveness request from another terminal while the backend is running.

```sh
curl -i http://127.0.0.1:5080/api/health
```

`GET /api/health` returns HTTP 200 with `Content-Type: application/json` and
body `{"status":"healthy"}`. It reports backend liveness in both Development
and Production and works with unavailable hardware and without an external account.
Press Ctrl+C to stop the host.

### API errors

The backend uses `application/problem+json` for request binding failures,
unhandled exceptions and otherwise empty error responses under `/api`.
The response includes `type`, `title` and `status`. Malformed JSON sent to
an endpoint that accepts a JSON body returns HTTP 400. An unexpected exception
returns HTTP 500 with a generic title in both Development and Production.
Exception diagnostics are available in the server logs.

### Backend tests

From the repository root with the .NET 10 SDK, run:

```sh
dotnet test tests/SmartDeskDashboard.Api.Tests/SmartDeskDashboard.Api.Tests.csproj
```

The first run restores the test packages from NuGet if they are not cached.
The unit test checks the host's URL configuration without starting it. The
integration tests start the real backend in the test process on OS-assigned
loopback ports. They check the health response, HTTP 404 for `/` and Problem
Details responses for malformed JSON, missing API routes and a controlled
server exception. The tests register a JSON endpoint for the malformed request
and a separate endpoint that throws the controlled exception. The test
environment must allow local loopback sockets. No separately running server,
fixed port, physical hardware or credentials are required.

### Browser end-to-end suite

The browser suite needs Node.js 24, the .NET 10 SDK, Python 3.9 or newer with
Playwright installed, and a local Chromium runtime. From the repository root,
set up a test environment and install the browser:

```sh
python3 -m venv .venv
source .venv/bin/activate
python3 -m pip install -r requirements.txt
python3 -m playwright install chromium
```

If Playwright's Chromium is absent, the test tries installed Google Chrome.
Set `E2E_CHROME_PATH` to use a specific Chrome or Chromium executable.
The test environment must allow loopback sockets and headless Chromium.
The browser command uses the repository's `.venv`. Activate it before running
the independent verification harness.

```sh
cd frontend
npm ci
npm run test:e2e
```

The command starts the Development backend with simulated hardware and Vite
on temporary loopback ports. At 1024 × 600 it checks touch navigation, all five
buttons, both encoder directions and the encoder click. It also checks focus
timer completion, independent RGB colours, disconnect and recovery, and the
size and placement of dashboard controls. It creates tasks in temporary
storage and verifies their state and the Home summary after a backend
restart. The final check serves a temporary production build against a
Production backend and checks that simulator controls, injection routes, and
developer diagnostics are unavailable. The runner closes the browser, stops
the servers and removes temporary data on completion, failure or Ctrl+C.
The suite uses simulated hardware and mock playback and requires no external
credentials.

## Python Environment and Browser Testing

The autonomous development harness uses Python, and browser-based end-to-end tests use Playwright with Chromium.

### First-time setup

From the repository root:

```bash
python3 -m venv .venv
source .venv/bin/activate
python3 -m pip install --upgrade pip
python3 -m pip install -r requirements.txt
python3 -m playwright install chromium
```

### Subsequent development sessions

Activate the existing virtual environment before running the autonomous harness or browser tests:

```bash
source .venv/bin/activate
```

Dependencies do not need to be reinstalled unless `requirements.txt` changes.

### Running browser tests

```bash
cd frontend
npm run test:e2e
cd ..
```

### Independent feature verification

From the repository root:

```bash
python3 scripts/verification.py --feature F033
```

Independent verification runs without invoking Codex and does not consume AI tokens.

### Deactivating the environment

```bash
deactivate
```

The Python virtual environment and Playwright are development dependencies and are not required to run the production dashboard on the Raspberry Pi.

### Browser checks for navigation and RGB diagnostics

Use Playwright for Python with Chromium or an installed Chrome executable.
Start a fresh Development backend and Vite server as above. For the
Production check, build the frontend with `npm run build` and serve the
output with `/api` proxied to a separate Production backend. This example
starts a Production backend from the repository root and serves the built
frontend from `frontend/` on a separate loopback port:

```sh
dotnet run --project backend/SmartDeskDashboard.Api.csproj --no-launch-profile -- --environment Production --urls http://127.0.0.1:5081
```

```sh
npm run build
node --input-type=module -e 'import { preview } from "vite"; await preview({preview:{host:"127.0.0.1",port:4173,strictPort:true,proxy:{"/api":{target:"http://127.0.0.1:5081",ws:true}}}});'
```

Run the targeted regression checks from the repository root:

```sh
python3 tests/browser/test_simulator_refinements.py http://127.0.0.1:5173 http://127.0.0.1:4173
```

Use `--chrome /path/to/chrome` to use an installed browser instead of the
Playwright Chromium runtime.

## Documentation

- [Project specification](docs/PROJECT_SPEC.md)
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

Early development. The backend host and React entry page are available for local development.
Hardware procurement is complete and physical assembly is pending.

This is a personal engineering and learning project.
