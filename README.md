
# Smart Desk Dashboard

A standalone, touchscreen-enabled personal dashboard powered
by a Raspberry Pi 4.

The project combines full-stack software development, physical
electronics and autonomous AI-assisted development.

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

Application startup, dependency installation and test
commands will be documented here once the frontend
and backend have been scaffolded.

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

Early development. Hardware procurement completed;
application implementation and physical assembly pending.

This is a personal engineering and learning project.
