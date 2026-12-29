
# Smart Desk Dashboard — Project Specification

Last updated: 28 December 2026
Project owner: Anthony
Project type: Personal electronics and software engineering
Development status: Repository initialised; hardware ordered

---

## 1. Project Overview

Design, develop and assemble a standalone smart touchscreen
dashboard that sits on a desk and operates independently
using a Raspberry Pi.

The original inspiration is a dedicated Spotify companion
display showing currently playing music, album artwork,
playback controls and synchronised lyrics.

The project has evolved into a modular personal dashboard
capable of displaying multiple applications, information
screens and interactive widgets.

The project is intended to combine:

- Full-stack software development.
- Raspberry Pi and Linux development.
- Physical electronics and GPIO programming.
- User interface and product design.
- Autonomous AI-assisted software engineering.

The finished product should function independently over
Wi-Fi without requiring a MacBook or phone to remain
connected for the dashboard itself to operate.

External services may still require their own connected
playback devices or network availability.

---

## 2. Project Objectives

### Primary Objectives

- Build a functional standalone smart desk dashboard.
- Develop a polished touchscreen-friendly interface.
- Support physical buttons and a clickable rotary encoder.
- Support three individually programmable RGB LEDs.
- Create a modular architecture for future applications.
- Automatically launch the application when powered on.
- Enable software development before hardware arrives.
- Learn how the software and physical electronics interact.

### Engineering Objectives

- Apply existing C#, .NET and React development experience.
- Learn Raspberry Pi OS and Linux administration.
- Learn GPIO, I2C and hardware communication.
- Maintain a clean, maintainable codebase.
- Implement automated testing.
- Experiment with autonomous coding agents.
- Maintain accurate project documentation.

This is a learning project as well as a functional product.

Architectural decisions should be documented and explained
rather than hidden behind unnecessarily complex abstractions.

---

## 3. Target Hardware

### Main Computer

- Raspberry Pi 4 Model B.
- 2GB RAM.
- ARM64 architecture.
- Wi-Fi connectivity.
- Passive aluminium heatsink case.
- Official 5.1V 3A USB-C power supply.

### Display

- 7-inch IPS colour LCD.
- Resolution: 1024 x 600 pixels.
- Five-point capacitive touchscreen.
- HDMI video input.
- USB touchscreen connection.
- Landscape orientation as the initial design target.

The exact display power requirements and cable bundle
must be verified after delivery.

### Physical Controls

- Five momentary pushbuttons.
- One clickable rotary encoder.
- Aluminium rotary encoder knob.

### Lighting

- PiicoDev 3x RGB LED module.
- Three individually programmable RGB LEDs.
- I2C communication.

### Storage

- Kingston Canvas Select Plus 64GB microSDXC.
- A1 application performance rating.

### Prototyping Components

- Solderless breadboard.
- Male-to-male jumper wires.
- Male-to-female jumper wires.
- PiicoDev breadboard adapter.
- PiicoDev connection cable.
- USB and HDMI cables.
- Existing aluminium Raspberry Pi case.

The initial electronics prototype must not require soldering.

### Budget

The original hardware procurement estimate was approximately
AUD $262.52, including estimated GST but excluding domestic
shipping.

Avoid unnecessary additional hardware purchases until the
existing components have been assembled and evaluated.

---

## 4. Hardware Architecture

The Raspberry Pi is the central processing device.

The touchscreen receives video through HDMI and touchscreen
input through USB.

The Raspberry Pi manages physical buttons and rotary encoder
input through GPIO.

The RGB LED module communicates through I2C.

The microSD card contains the operating system, application
and persistent local data.

The device connects to external services through Wi-Fi.

### Preliminary GPIO Allocation

The original proposed BCM GPIO mapping is:

| Function | BCM GPIO | Physical Pin |
|---|---:|---:|
| Button 1 | 5 | 29 |
| Button 2 | 6 | 31 |
| Button 3 | 13 | 33 |
| Button 4 | 19 | 35 |
| Button 5 | 26 | 37 |
| Encoder A | 17 | 11 |
| Encoder B | 27 | 13 |
| Encoder pushbutton | 22 | 15 |
| I2C SDA | 2 | 3 |
| I2C SCL | 3 | 5 |
| 3.3V supply | N/A | 1 |
| Ground | N/A | 6 |

This is a preliminary proposal, not a verified wiring plan.

Do not treat it as authorisation to connect components.

Verify component-specific manufacturer documentation,
electrical requirements and pin labels before assembly.

GPIO assignments should be configurable rather than embedded
throughout application logic.

### Hardware Requirements

- Validate voltage compatibility before connecting components.
- Verify display power requirements.
- Support button debouncing.
- Support reliable rotary encoder direction detection.
- Support independent control of all three LEDs.
- Document the final verified GPIO configuration.
- Handle absent or disconnected hardware gracefully.

---

## 5. Development Environment

### Development Machine

Apple MacBook Air M2.

Installed development tools:

| Tool | Version |
|---|---|
| Architecture | ARM64 |
| .NET SDK | 10.0.402 |
| Node.js | 24.24.0 |
| npm | 11.21.3 |
| Python | 3.9.6 |
| Git | 2.33.0 |
| VS Code | 1.147.0 |
| Codex CLI | 0.180.0 |

Development takes place primarily on macOS.

Application functionality must be developed and tested without
requiring access to a physical Raspberry Pi.

### Deployment Environment

- Raspberry Pi OS 64-bit, subject to compatibility verification.
- Raspberry Pi 4 ARM64.
- Local graphical environment.
- Chromium or another appropriate kiosk-capable browser.
- SSH access for remote administration.
- Local Wi-Fi network.

The application must support both macOS ARM64 development
and Linux ARM64 deployment.

---

## 6. Software Technology Stack

### Frontend

- React.
- TypeScript.
- Vite.
- HTML and CSS.
- Appropriate automated frontend testing tools.

### Backend

- C#.
- ASP.NET Core.
- .NET 10.
- Minimal APIs.
- Dependency injection.
- Background services where necessary.
- REST API endpoints.
- SignalR or WebSockets for real-time communication.

SignalR is the preferred initial real-time communication
approach, subject to architectural review.

### Local Persistence

SQLite is the preferred database when structured persistence
becomes necessary.

Use simple configuration files and application state where
a database is unnecessary.

Do not introduce PostgreSQL or another external database
server without a demonstrated requirement.

### Hardware Integration

Use C# hardware interfaces to isolate the application from
physical hardware implementations.

Evaluate:

- .NET IoT GPIO and I2C libraries.
- Python GPIO Zero.
- Compatible PiicoDev Python libraries.

Prefer a direct .NET implementation if it reliably supports
the purchased components.

A lightweight Python hardware service is acceptable if native
.NET integration is insufficient.

Do not introduce another language or service without
documenting the reason.

### Autonomous Development

- Codex CLI.
- ChatGPT Business authentication.
- Python-based autonomous agent orchestration.
- Git-based progress persistence.
- GitHub Copilot as an optional secondary coding agent.

The autonomous agent harness is a development tool.

It must not be required for normal device operation.

---

## 7. Architectural Principles

Use a modular monolith rather than microservices.

Maintain clear logical separation between:

- Presentation.
- Application logic.
- Dashboard modules.
- Hardware abstraction.
- External integrations.
- Persistence and configuration.

The intended communication flow is:

Physical or simulated hardware
    -> Hardware abstraction layer
    -> Application event handling
    -> Dashboard state and actions
    -> REST API / real-time communication
    -> React frontend

Touchscreen interactions can initiate the same application
actions as physical hardware controls.

### Core Requirements

- Hardware-independent application logic.
- Dependency injection for hardware providers.
- Modular dashboard pages.
- Shared navigation and styling.
- Context-aware physical control mappings.
- Centralised configuration.
- Consistent error handling.
- Graceful degradation when services are unavailable.
- Testable external integrations.
- Minimal resource consumption.

Avoid:

- Microservices.
- Kubernetes.
- Unnecessary Docker infrastructure.
- Unnecessary cloud hosting.
- Overengineered design patterns.
- Tight coupling to Raspberry Pi-specific libraries.
- Introducing infrastructure before it is needed.

---

## 8. Proposed Repository Structure

smart-desk-dashboard/
├── backend/
├── frontend/
├── tests/
├── docs/
│   ├── PROJECT_SPEC.md
│   ├── ARCHITECTURE.md
│   └── HARDWARE.md
├── scripts/
│   └── autonomous_agent.py
├── .agent/
│   ├── prompts/
│   │   ├── initializer.md
│   │   └── coding.md
│   ├── feature_list.json
│   └── progress.md
├── AGENTS.md
├── README.md
└── .gitignore

The internal backend and frontend directory structures
should be established during the architecture and
application foundation milestones.

Do not create excessive projects or layers before
their responsibilities are understood.

---

## 9. Hardware Abstraction Layer

The hardware abstraction layer is a core requirement.

Dashboard modules must not directly read GPIO pins or
communicate with the RGB module.

Define interfaces or equivalent contracts for:

- Physical button input.
- Rotary encoder rotation.
- Rotary encoder press.
- RGB LED output.
- Hardware availability.
- Hardware initialisation and disposal.

### Normalised Hardware Events

The application should recognise logical events such as:

- ButtonPressed.
- ButtonReleased.
- EncoderRotatedClockwise.
- EncoderRotatedCounterClockwise.
- EncoderPressed.
- EncoderReleased.
- HardwareConnected.
- HardwareDisconnected.

These names are illustrative and may be refined during
implementation.

Application behaviour should depend on logical hardware
events rather than specific electrical pin transitions.

### Hardware Providers

Implement at least two hardware providers:

1. Simulated hardware provider.
2. Raspberry Pi hardware provider.

Both providers should implement the same contracts and
produce equivalent logical events.

Select the appropriate provider through application
configuration.

The simulated provider must not require Raspberry Pi
libraries, GPIO access or connected electronics.

---

## 10. Hardware Simulator

The simulator enables full application development on
the MacBook before the Raspberry Pi arrives.

Provide a development-only browser interface representing
the physical device controls.

### Simulator Controls

- Button 1.
- Button 2.
- Button 3.
- Button 4.
- Button 5.
- Rotate encoder clockwise.
- Rotate encoder counter-clockwise.
- Press encoder.
- Visual representation of RGB LED 1.
- Visual representation of RGB LED 2.
- Visual representation of RGB LED 3.

Simulated physical actions should enter the backend through
the simulated hardware provider rather than bypassing
application event handling.

The RGB visualisations should reflect the same application
output state that will drive the physical RGB module.

### Simulator Development Features

- Display recent logical hardware events.
- Display the currently active dashboard page.
- Display current control mappings.
- Display current backend-applied RGB colours and active diagnostic overrides.
- Set a diagnostic RGB colour or turn off any individual LED, turn all LEDs
  off, and restore application lighting through the shared backend output.
- While the simulated hardware is connected, each diagnostic override takes
  precedence on its LED until restored or the backend restarts. Application
  lighting continues to update in the background and resumes at its latest
  value when the overrides are cleared. During a disconnect, the simulator
  shows the last applied output.
- Simulate hardware unavailability where practical.
- Support repeatable automated testing.

Keyboard shortcuts may be added for development convenience.

Simulator controls and injection endpoints must not be
exposed in normal production operation.

### Simulator Success Criteria

A developer can test navigation, contextual controls,
encoder behaviour and RGB output without owning or
connecting any physical hardware.

---

## 11. User Interface Design

The interface should resemble a dedicated consumer
electronics product rather than a conventional website
or desktop application.

### Design Direction

- Modern.
- Minimal.
- Visually polished.
- Large and readable typography.
- Touch-friendly interactions.
- Consistent visual styling.
- Clear navigation.
- Minimal clutter.
- Original application design.

Use a dark theme as an initial design preference,
subject to user review.

### Display Requirements

- Optimise for 1024 x 600 landscape resolution.
- Avoid unnecessary vertical scrolling.
- Keep important information visible at a glance.
- Use appropriately sized touch targets.
- Avoid interactions that depend on mouse hover.
- Support touchscreen and physical navigation.
- Maintain readable contrast.
- Ensure content remains within display boundaries.

### Development Preview

Provide an accurate 1024 x 600 dashboard preview
on larger development displays.

Development simulator controls may appear separately
from the dashboard preview.

The simulator must not change the actual production
dashboard layout.

### Shared UI Components

Develop reusable components for:

- Dashboard page layouts.
- Navigation.
- Buttons.
- Status indicators.
- Loading states.
- Empty states.
- Error states.
- Charts.
- Application-specific information cards.

Avoid creating a large design-system framework before
reusable requirements emerge.

---

## 12. Dashboard Navigation

The application should support multiple independent
dashboard modules.

Initially planned modules:

- Home.
- Spotify.
- Calendar.
- Productivity.
- Weather.
- Fitness.
- Investments.
- Device Settings.

Modules should be individually extensible.

Adding a future module should not require restructuring
the hardware integration or unrelated modules.

### Home Dashboard

The home page should provide:

- Current date and time.
- Navigation to available dashboard modules.
- Appropriate summaries from configured modules.
- Device or connectivity status where useful.

The precise summary widgets and layout remain subject
to visual design review.

---

## 13. Physical Control Behaviour

The physical controls should be programmable and
context-aware.

### Proposed Default Control Mappings

| Control | Default Behaviour |
|---|---|
| Button 1 | Navigate home |
| Button 2 | Next dashboard page |
| Button 3 | Previous dashboard page |
| Button 4 | Previous track or contextual action |
| Button 5 | Next track or contextual action |
| Rotate encoder | Volume, scrolling or adjustment |
| Press encoder | Play/pause or selection |

These mappings are initial defaults, not permanent
hardware restrictions.

### Contextual Examples

Spotify:

- Rotate encoder: adjust playback volume.
- Press encoder: play or pause.
- Button 4: previous track.
- Button 5: next track.

Calendar:

- Rotate encoder: scroll calendar events.
- Press encoder: select or expand an event.

Productivity:

- Rotate encoder: adjust focus timer duration.
- Press encoder: start, pause or resume timer.

### Control Mapping Architecture

Centralise control mappings.

Avoid placing unrelated hardware event subscriptions
throughout dashboard components.

Changing the active dashboard page should determine
the applicable contextual actions.

Global actions such as returning home should remain
predictable.

---

## 14. RGB LED Behaviour

The device contains three individually programmable RGB LEDs.

Support:

- Independent RGB values for each LED.
- Turning individual LEDs on and off.
- Configurable brightness where supported.
- Coordinated colour changes.
- Application-specific status indications.

### Potential Use Cases

- Spotify playback status.
- Album artwork-inspired colours.
- Focus timer status.
- Upcoming calendar events.
- Success and error feedback.
- Application-specific colour themes.
- Device connectivity status.

RGB LEDs should not be permanently assigned to one
specific application.

Define predictable precedence between application
lighting and important device status indications.

Avoid unnecessary rapid flashing.

---

## 15. Spotify Dashboard

Spotify is the original inspiration for the project
and the highest-priority external integration.

### Display Requirements

Display, where available:

- Current track name.
- Artist name.
- Album name.
- Album artwork.
- Playback progress.
- Total duration.
- Playback state.
- Current playback device.
- Volume level.

### Playback Controls

Support, where permitted:

- Play.
- Pause.
- Next track.
- Previous track.
- Volume adjustment.
- Playback progress adjustment if supported.

Playback actions should support both touchscreen
and physical controls.

### Playback Architecture

The Raspberry Pi acts as a Spotify companion device.

Audio may continue playing through:

- Phone.
- Laptop.
- Network-connected speakers.
- Another supported Spotify playback device.

The Raspberry Pi does not need to play audio itself
for the initial implementation.

Use supported Spotify APIs and authorised integrations.

Do not assume Bluetooth exposes all required playback
metadata or control capabilities.

### Authentication

- Investigate current Spotify developer requirements.
- Verify applicable account or subscription requirements.
- Verify available API endpoints and playback scopes.
- Use a supported authentication flow.
- Handle access-token expiration and refresh.
- Store credentials securely.
- Never commit credentials.

### Connection and Authorization

- Restore a saved authorization automatically on startup, without user action.
- When Spotify is selected but not authorized, show a disconnected Spotify page
  that offers **Connect Spotify**.
- Provide Connect and Disconnect controls within Settings. Disconnect removes
  the local credential; revoking access at Spotify is a separate owner action.
- Report expired or revoked authorization as requiring authorization again.
- Keep every other dashboard function working without Spotify authorization.
- Keep authorization on the backend's loopback endpoint. On the Raspberry Pi,
  the owner can authorize from a MacBook by forwarding its
  `127.0.0.1:5080` to the Pi's `127.0.0.1:5080` over SSH. Do not expose the
  callback to the network or relax its existing protections.
- Persist the refresh token only in protected storage: macOS Keychain, or a
  separately approved Linux store that needs no elevated privileges. Without
  approved storage, fail closed rather than writing plaintext configuration.
- Existing approval, live-access and device verification gates still apply.

Possible future enhancement, not required for the MVP: phone-based QR
authorization. It would need its own security design and owner approval.

### Lyrics

Synchronised lyrics are a desired feature but are
conditional on legitimate access to suitable lyrics data.

Do not assume that the Spotify public API provides lyrics.

Investigate authorised lyrics providers and their terms.

Do not scrape, reconstruct or obtain protected lyrics
through unauthorised sources.

When lyrics are unavailable, display an appropriate
fallback rather than failing the music dashboard.

### Offline and Error Behaviour

Handle:

- No active playback.
- No active playback device.
- Expired authentication.
- Network failure.
- API rate limiting.
- Missing artwork.
- Unsupported playback controls.
- Unavailable lyrics.

Spotify integration must not prevent other dashboard
modules from functioning.

---

## 16. Calendar Dashboard

Integrate with Google Calendar using authorised APIs.

### Desired Features

- Today's schedule.
- Upcoming appointments.
- Next calendar event.
- Event start and end times.
- Meeting countdowns.
- Weekly calendar overview.
- Contextual scrolling using the rotary encoder.

Use Melbourne as the initial display timezone.

Timezone handling must correctly account for daylight
saving changes.

### Authentication and Privacy

Use supported Google authentication methods.

Request only the permissions required for implemented
functionality.

Read-only calendar access is preferred initially.

Display an appropriate setup or disconnected state
when no account is configured.

---

## 17. Productivity Dashboard

Provide personal productivity tools that can operate
locally on the dashboard.

### To-Do List

Support:

- Creating tasks.
- Viewing tasks.
- Completing tasks.
- Removing tasks.
- Persisting task state locally.

### Daily Priorities

Allow the user to maintain a small list of important
tasks for the current day.

### Focus Timer

Support:

- Configurable session duration.
- Start.
- Pause.
- Resume.
- Reset.
- Session completion notification.
- Remaining time display.
- RGB status indications.

The rotary encoder should be capable of adjusting
the session duration.

The timer should remain accurate when switching
between dashboard pages.

Persist relevant timer state if necessary to support
reliable restart behaviour.

### Future Improvements

Potential integration with external task-management
applications.

Do not implement external task integration before
the local productivity features are stable.

---

## 18. Weather Dashboard

Provide local weather information for Melbourne.

### Desired Features

- Current temperature.
- Current weather conditions.
- Daily forecast.
- Upcoming weather conditions.

Use an authorised weather data provider.

Allow location configuration where practical.

Cache weather information appropriately and avoid
unnecessary API requests.

Display the last update time and handle unavailable
or stale data gracefully.

---

## 19. Fitness Dashboard

Provide visual summaries of personal fitness data.

### Desired Features

- Bodyweight trends.
- Weekly progress.
- Recorded calorie and macro information.
- Training information.
- Historical charts.

### Google Sheets Integration

Support reading data from existing personal tracking
spreadsheets through authorised Google APIs.

Do not assume spreadsheet names, column structures
or worksheet formats before inspecting the actual data.

Use configurable data mappings where appropriate.

Avoid unnecessary write access to existing spreadsheets.

### LiftingCast Tracker Integration

The separate LiftingCast Tracker project uses:

- .NET.
- React.
- TypeScript.
- PostgreSQL.

Potential future integration includes:

- Competition information.
- Upcoming meets.
- Live competition information.
- Training or powerlifting summaries where available.

Do not modify the separate LiftingCast repository
as part of this project without explicit permission.

Treat LiftingCast as an external integration.

---

## 20. Investment Dashboard

Provide informational summaries of investments.

### Desired Features

- Portfolio overview.
- Watchlists.
- ETF and stock prices.
- Daily price changes.
- Historical performance charts.

### Data Sources

Use official APIs or authorised market data providers.

Investigate whether legitimate Stake portfolio
integration is available.

Do not assume direct brokerage integration is supported.

If no authorised portfolio integration exists, support
manual portfolio configuration or imported user-provided
portfolio data as a potential alternative.

Display currency, data timestamps and delayed-data status
where applicable.

### Restrictions

- No automated trading.
- No order placement.
- No unauthorised brokerage access.
- No hardcoded brokerage credentials.
- No financial transactions.

Investment functionality is a visual information
dashboard only.

---

## 21. Device Settings

Provide access to relevant application settings.

Potential settings include:

- Display theme.
- Dashboard location.
- Timezone.
- Enabled dashboard modules.
- Physical control mappings.
- RGB preferences.
- Connected integration status.
- Hardware provider status.

Where appropriate, settings should persist across
application restarts.

Sensitive credentials must not be displayed or
returned through unrestricted settings endpoints.

The development hardware-provider configuration
should be controlled through trusted configuration,
not an unrestricted production setting.

---

## 22. External Integration Architecture

Each external service should have a clearly defined
integration boundary.

Dashboard modules should not be tightly coupled
to external API response formats.

Use internal models representing only the data
required by the dashboard.

### Requirements

- Secure authentication.
- Token expiration handling.
- Appropriate request timeouts.
- Error handling.
- Rate-limit handling.
- Configurable refresh frequencies.
- Data caching where beneficial.
- Mock implementations for automated tests.
- Appropriate unavailable or disconnected states.

Do not introduce paid services without user approval.

Do not assume API access is available simply because
an external service exists.

A missing API credential must not prevent the
application or test suite from starting.

---

## 23. Application State and Communication

The frontend and backend should maintain clear
responsibilities.

### Backend Responsibilities

- Hardware integration.
- Logical hardware event processing.
- External API communication.
- Authentication token management.
- Local persistence.
- Authoritative application state where required.
- Production device and integration status.

### Frontend Responsibilities

- Rendering dashboard pages.
- User interactions.
- Touchscreen navigation.
- Visual feedback.
- Displaying relevant application state.
- Appropriate loading and error handling.

### Communication

Use REST APIs for request-response operations.

Use SignalR or another reviewed real-time transport
for server-initiated events where appropriate.

Potential real-time events:

- Physical button input.
- Rotary encoder input.
- RGB output changes.
- Device status changes.
- Spotify playback updates.
- Focus timer state changes.

The precise API and event contracts must be
documented during implementation.

---

## 24. Security Requirements

- Never commit secrets, tokens or credentials.
- Use environment variables or appropriate secure
  local credential storage.
- Provide example configuration without real secrets.
- Perform input validation.
- Avoid logging sensitive authentication information.
- Request minimum external service permissions.
- Disable development-only endpoints in production.
- Restrict access to local device services appropriately.
- Do not expose the backend publicly by default.
- Do not modify system security settings automatically.
- Do not run application services as root unnecessarily.
- Do not execute arbitrary commands from dashboard input.

External credentials should be configured by the
project owner when required.

---

## 25. Performance Requirements

The production device is a Raspberry Pi 4 with 2GB RAM.

Optimise for reliable performance on constrained hardware.

### Requirements

- Responsive touchscreen interactions.
- Responsive physical input handling.
- Efficient frontend rendering.
- Reasonable memory consumption.
- Avoid excessive background polling.
- Avoid unnecessary database services.
- Avoid unbounded event queues.
- Avoid repeated unnecessary external API calls.
- Cancel background operations appropriately.
- Support graceful handling of temporary network failures.

Performance benchmarks should eventually be measured
on the actual Raspberry Pi.

Do not claim device-specific performance based only
on MacBook testing.

---

## 26. Testing Strategy

Testing is a required part of development.

### Backend Unit Tests

Cover:

- Logical hardware event handling.
- Button and rotary event processing.
- Contextual control mappings.
- RGB state management.
- Application state transitions.
- Timer calculations.
- External integration error handling.

### Backend Integration Tests

Cover:

- API endpoints.
- Service configuration.
- Dependency injection.
- Simulated hardware integration.
- Real-time event communication where practical.
- Persistence when implemented.

### Frontend Tests

Cover:

- Page navigation.
- Dashboard components.
- Loading and error states.
- Hardware-driven UI actions.
- Simulator controls.
- Touchscreen-friendly functionality.

### End-to-End Tests

Cover critical workflows such as:

- Launching the application.
- Switching dashboard pages.
- Simulating physical inputs.
- Updating RGB output.
- Starting and stopping a focus timer.
- Displaying simulated Spotify playback data.

### Physical Hardware Tests

Perform separately once the hardware arrives.

Physical tests include:

- Touchscreen operation.
- Individual button inputs.
- Rotary encoder direction and press detection.
- RGB LED control.
- Display stability.
- Device reboot and automatic startup.
- Resource consumption.
- Network recovery.

A passing simulator test does not constitute
passing physical hardware verification.

---

## 27. Deployment Requirements

The application should operate locally on the
Raspberry Pi.

### Deployment Approach

- Develop locally on macOS.
- Build and test the application.
- Produce Linux ARM64-compatible application outputs.
- Transfer or deploy application files over the
  local network.
- Configure required environment settings.
- Start the backend as a managed service.
- Display the production frontend in kiosk mode.

Prefer serving the production React build through
the ASP.NET Core application where practical.

Avoid requiring a Vite development server or Node.js
runtime for normal production device operation.

### Automatic Startup

Use systemd or another appropriate supported mechanism
to manage application startup.

The physical device should eventually:

1. Power on.
2. Boot Raspberry Pi OS.
3. Start the backend.
4. Launch the browser in kiosk mode.
5. Display the dashboard.
6. Initialise available hardware and integrations.

Unavailable external services should not prevent
the dashboard from launching.

Document manual administration and kiosk recovery
procedures.

---

## 28. Physical Enclosure

The aluminium case currently purchased protects only
the Raspberry Pi.

It does not provide an enclosure for the complete
dashboard device.

The final physical design may include:

- Touchscreen mounting.
- Desktop stand.
- Five accessible buttons.
- Rotary encoder mounting.
- Visible RGB LEDs.
- Integrated Raspberry Pi compartment.
- Concealed cable management.
- Adequate ventilation.
- Maintenance access.

Evaluate fabrication approaches including:

- 3D printing.
- Acrylic.
- Other affordable materials.

Do not finalise enclosure dimensions until the actual
components have been received and measured.

The initial prototype should prioritise functionality
over final enclosure aesthetics.

---

## 29. Development Roadmap

### Phase 0 — Development Foundation

- Initialise Git repository.
- Complete project specification.
- Define engineering instructions.
- Configure autonomous coding harness.
- Generate and review feature list.
- Establish development commands.
- Establish testing strategy.

### Phase 1 — Application Foundation

- Scaffold ASP.NET Core backend.
- Scaffold React and TypeScript frontend.
- Implement backend health endpoint.
- Establish frontend-backend communication.
- Implement dashboard shell and navigation.
- Establish shared visual styling.
- Add automated test infrastructure.

### Phase 2 — Hardware Simulation

- Define hardware abstraction contracts.
- Implement simulated hardware provider.
- Implement five virtual pushbuttons.
- Implement virtual rotary encoder.
- Implement three virtual RGB LEDs.
- Implement logical hardware event processing.
- Implement context-aware control mapping.
- Verify end-to-end simulated interactions.

### Phase 3 — Initial Dashboard Modules

- Implement Home dashboard.
- Implement Spotify dashboard using mock data.
- Implement local focus timer.
- Implement basic local task management.
- Implement Settings foundation.
- Validate layouts at 1024 x 600 pixels.

### Phase 4 — Spotify Integration

- Investigate current Spotify API requirements.
- Verify developer access and account restrictions.
- Implement authorised authentication.
- Implement playback information retrieval.
- Implement supported playback controls.
- Connect physical control abstractions.
- Implement graceful unavailable states.
- Evaluate legitimate lyrics integration.

### Phase 5 — Raspberry Pi Setup

- Receive and inspect hardware.
- Install Raspberry Pi Imager.
- Flash Raspberry Pi OS.
- Configure Wi-Fi and SSH.
- Confirm successful boot.
- Confirm remote administration.
- Connect and test touchscreen.
- Verify display resolution and orientation.
- Verify display power stability.

This phase can begin earlier if hardware arrives.

### Phase 6 — Physical Hardware Integration

- Verify component documentation.
- Produce an actual wiring diagram.
- Test one physical pushbutton.
- Test all five physical pushbuttons.
- Test rotary encoder.
- Test encoder pushbutton.
- Test I2C communication.
- Test independent RGB LED control.
- Implement Raspberry Pi hardware provider.
- Run physical hardware acceptance tests.

### Phase 7 — Deployment

- Produce ARM64-compatible builds.
- Deploy the application to the Raspberry Pi.
- Configure automatic backend startup.
- Configure kiosk mode.
- Test reboot behaviour.
- Test network interruption and recovery.
- Verify physical controls.
- Measure resource consumption.

### Phase 8 — Additional Integrations

Implement individually:

1. Google Calendar.
2. Weather.
3. Fitness and Google Sheets.
4. LiftingCast Tracker.
5. Investments.
6. Additional personal dashboard modules.

Review each integration before starting the next.

### Phase 9 — Product Polish

- Refine interface.
- Improve accessibility and responsiveness.
- Measure physical components.
- Design enclosure or desktop stand.
- Finalise cable management.
- Improve deployment documentation.
- Complete physical reliability testing.

---

## 30. Minimum Viable Product

The MVP is a functional simulated smart desk dashboard
that can eventually be deployed to physical hardware.

### Software MVP Requirements

- Working React and TypeScript frontend.
- Working .NET 10 backend.
- Dashboard navigation.
- 1024 x 600 display layout.
- Home dashboard.
- Mock Spotify playback dashboard.
- Functional local focus timer.
- Hardware abstraction layer.
- Five simulated physical buttons.
- Simulated clickable rotary encoder.
- Three simulated RGB LEDs.
- Context-aware control mappings.
- Automated tests.
- Documented local startup instructions.

### Physical MVP Requirements

Once hardware arrives:

- Application deployed to Raspberry Pi.
- Functional touchscreen.
- All five physical buttons operational.
- Rotary encoder operational.
- Three individually controllable RGB LEDs.
- Automatic application startup.
- Reliable local Wi-Fi operation.

### First External Integration Milestone

- Authorised Spotify authentication.
- Current playback information.
- Album artwork.
- Supported playback controls.
- Graceful error and disconnected states.

If Spotify developer access is unavailable, record the
blocker and retain a functional simulated integration.

Synchronised lyrics are not a mandatory MVP acceptance
criterion.

Calendar, investments, fitness, weather and additional
external integrations are later milestones.

---

## 31. Autonomous Development Workflow

Use a two-stage autonomous coding process.

### Initializer Agent

The initializer must:

- Read this project specification.
- Read AGENTS.md.
- Inspect the repository.
- Identify logical implementation milestones.
- Generate approximately 20-40 initial actionable
  features, primarily covering the software MVP.
- Define dependencies between features.
- Define measurable acceptance criteria.
- Identify required automated verification.
- Identify features requiring human or physical testing.
- Produce .agent/feature_list.json.
- Initialise .agent/progress.md.

Future integrations should remain in the roadmap and
be expanded into feature batches as they are approved.

The initializer must not implement application features.

The initial feature list must be reviewed before
autonomous implementation begins.

### Coding Agent

Each coding session must:

1. Read the project specification.
2. Read AGENTS.md.
3. Inspect the repository and previous progress.
4. Select one unblocked feature.
5. Review its acceptance criteria.
6. Implement the feature.
7. Add or update appropriate tests.
8. Execute relevant verification.
9. Record test results.
10. Update the feature status.
11. Record blockers and architectural decisions.
12. End the session.

### Session Management

- Prefer fresh contexts between coding sessions.
- Persist progress through project files and Git.
- Enforce iteration limits.
- Stop when no measurable progress occurs.
- Stop when human approval is required.
- Stop when necessary hardware is unavailable.
- Stop before introducing paid services.

The initial autonomous run should be limited to
one coding session.

Expand to multiple sessions only after validating
the workflow.

### Feature Status

Suggested initial status values:

- pending
- complete
- blocked

Physical verification and other human acceptance
requirements must be recorded explicitly.

The agent must never mark incomplete or unverified
functionality as fully complete.

### Verification

Agent-reported test results are not sufficient for
fully unattended development.

The harness should eventually support independent
execution of required verification commands.

Until independent verification is implemented,
the project owner must review test results and
changes at controlled checkpoints.

### Version Control

- Establish Git checkpoints before autonomous runs.
- Keep changes attributable to individual features.
- Review generated changes.
- Do not push to remote repositories automatically.
- Do not modify unrelated repositories.

Record important architectural decisions in
project documentation.

---

## 32. Future Expansion

Potential additional features include:

- Smart home controls.
- Notifications.
- Personal analytics.
- Additional custom widgets.
- Additional music services.
- Advanced calendar views.
- Configurable dashboard layouts.
- Additional device themes.

Future functionality should extend the modular
architecture rather than require a complete redesign.

Do not independently implement speculative features
that take priority away from the MVP.

---

## 33. Non-Goals

The following are outside the initial project scope:

- Commercial manufacturing.
- Multi-user accounts.
- Public internet hosting.
- Cloud infrastructure.
- Microservices.
- Automated financial trading.
- Full music streaming client implementation.
- Replacing the user's existing music playback devices.
- Unauthorised access to protected music or lyrics.
- Unauthorised external service integrations.
- Purchasing additional components without approval.
- Finalised enclosure design before hardware inspection.

---

## 34. Project Success Criteria

The project is successful when:

- The application runs independently on the Raspberry Pi.
- The touchscreen provides a polished dashboard experience.
- Physical buttons and rotary encoder work reliably.
- All three RGB LEDs can be controlled individually.
- The dashboard supports multiple extensible applications.
- Software development can continue using the simulator.
- External services fail gracefully when unavailable.
- Spotify companion functionality works where authorised.
- The device launches automatically when powered on.
- Configuration and application data persist appropriately.
- The application is documented and maintainable.
- Critical application workflows have automated tests.
- Actual hardware operation has been physically verified.
- The project owner understands the software architecture
  and physical hardware implementation.

Prioritise a working, understandable and reliable product
over unnecessary complexity or premature visual polish.

## 35. Product design and user experience

The dashboard targets a 1024 × 600 landscape touchscreen.

Visual and interaction requirements are defined in docs/design/.

Every application must follow the approved design system and
its corresponding module specification.

Applications may contain multiple contextual subviews with
touch gestures and accessible alternative navigation.

Substantial visual and interaction changes require owner
approval before implementation.

Design specifications do not override security requirements,
provider contracts, architecture decisions or approval gates.

The owner approved the overall minimalist, typographic direction, readable
touch controls and the Paper (warm light), Carbon (warm dark) and Midnight
(cool dark) palettes. Individual layouts remain subject to owner review.
Use one shared component system with semantic colour tokens, not separate
screen implementations per palette.

Planned Settings appearance supports fixed mode using any palette, and
automatic mode with independently selected daytime and nighttime palettes and
start times. Defaults are Automatic, Paper at 07:00 and Carbon at 21:00, in
the configured application timezone or Australia/Melbourne when not configured.
Changes preview immediately and temporarily; an explicit Apply saves valid
preferences, while Cancel restores previously saved settings. Reject identical
day and night start times and direct users to fixed mode for a constant
appearance. Validated applied preferences persist across application/device
restarts. Calculate the effective theme at startup and
update it while running, including overnight and daylight-saving transitions,
without external services, page reloads or resetting timers, playback, active
applications or subviews. Invalid preferences are rejected or safely recovered
using documented defaults. Respect reduced motion.
Physical brightness, screen sleep and other device capabilities are separately
approved work.

Global application navigation and existing physical button and encoder meanings remain
backend-authoritative. Within applications, provide labelled accessible tabs
and horizontal gestures with active-view indication,
cancellation and conflict handling for vertical scrolling, sliders, playback
controls and form inputs. Presentation-only subview state should stay local;
new subview-specific hardware mappings require an explicit shared contract,
tests and existing approval gates. Preserve Spotify physical playback controls
across its subviews.

Planned module scope includes independently available Home summaries; Spotify
now-playing, devices and a synchronised lyrics subview; read-only calendar day,
week and upcoming views; current/hourly/extended weather with attribution;
focus, tasks and daily priorities; read-only fitness trends and nutrition;
market watchlists and history without trading; and Settings status, appearance,
ordering and hardware mappings. Module specifications and feature acceptance
criteria determine supported details. Lyrics UI uses synthetic timed fixtures
first; F074's separate opt-in, provider and display-rights gates remain
mandatory for live lyrics. No unauthorised scraping is permitted. Existing
tasks persist; focus timer state survives navigation but resets on backend
restart under the existing owner decision. Physical-device acceptance waits
for hardware.