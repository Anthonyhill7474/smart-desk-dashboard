# Product design — v0.2

On 2026-12-29 the owner approved the **general visual direction**: a
minimalist, typographic, premium desk instrument for a 1024 × 600 landscape
touchscreen. It should be readable, uncluttered, accessible and useful as an
ambient display. The owner also approved the three palette names and automatic
appearance defaults below. This approval is not final approval of every
individual layout, animation, control mapping or concept.

Open [the mockup gallery](mockups/index.html) in a browser. Use its theme
buttons to compare palettes, select a screen title for a full-size concept,
and press Escape to return. The `screen` query parameter can select a screen,
for example `mockups/index.html?screen=settings-display`. Screen IDs are listed
in [mockups/screen-ids.txt](mockups/screen-ids.txt). The gallery uses synthetic
illustrative content and is not the application; its controls are not evidence
of implemented features or owner acceptance.

## Reference screenshots

Each screen ID has a committed 1024 × 600 PNG in both palettes used by the
automatic defaults:

    references/paper/<screen-id>.png
    references/carbon/<screen-id>.png

Coding agents view these files instead of rendering the gallery. They are
static normal states with the same approval status as the mockups: not
individually approved layouts, and not pixel-perfect targets. Midnight uses
the [design system](DESIGN_SYSTEM.md) tokens; loading, error and other states
and interactions come from the written specifications.

After changing the mockups or screen IDs, the owner regenerates the references
on the host, reviews them and commits them together:

    .venv/bin/python scripts/capture_design_references.py

`python3 -m unittest tests.harness.test_design_references` fails if a
reference is missing, has the wrong size or is out of date with the mockup.

## Approved appearance direction

One shared component system uses semantic colour tokens for Paper (warm light),
Carbon (warm dark) and Midnight (cool dark). Fixed mode allows any palette.
Automatic mode independently selects daytime and nighttime palettes and start
times. Defaults: **Automatic**, **Paper at 07:00**, **Carbon at 21:00**, in the
configured application timezone or Australia/Melbourne when not configured.
Reject identical day and night start times and direct users who want a constant
palette to fixed mode. Appearance changes preview immediately but temporarily:
**Apply** saves valid preferences; **Cancel** restores the previously saved
settings. F081–F084 are pending; appearance persistence and scheduling do not
yet exist. Brightness and screen sleep are separate, unapproved capabilities.

## Reference index

Before applicable user-facing work, read this file, [DESIGN_SYSTEM.md](DESIGN_SYSTEM.md),
[INTERACTION_GUIDELINES.md](INTERACTION_GUIDELINES.md), the relevant module
specification and referenced gallery screens. Use this index for existing
features as well as new feature descriptions:

| Module / applicable features | Specification | Screen IDs |
| --- | --- | --- |
| Home: F031, F087; summaries in F047, F052, F057, F059, F063 | [Home](modules/home.md) | `home` |
| Spotify: F022–F023, F026, F040–F045, F074, F077–F079, F088–F089 | [Spotify](modules/spotify.md) | `spotify`, `lyrics`, `devices` |
| Calendar: F046–F050 | [Calendar](modules/calendar.md) | `calendar`, `calendar-week` |
| Weather: F051–F054 | [Weather](modules/weather.md) | `weather`, `weather-week` |
| Productivity: F025, F029, F055, F057, F090 | [Productivity](modules/productivity.md) | `productivity`, `tasks`, `priorities` |
| Fitness: F058–F061 | [Fitness](modules/fitness.md) | `fitness`, `fitness-nutrition`, `fitness-training` |
| Investments: F062–F066 | [Investments](modules/investments.md) | `investments`, `investment-history` |
| Settings: F030, F041, F067–F069, F084 | [Settings](modules/settings.md) | `settings`, `settings-display`, `settings-controls` |

F081–F086 establish shared design, appearance and navigation foundations;
F091–F092 verify cross-module consistency and record final owner acceptance.
The default backlog prioritizes F081, the generic preferences prerequisite
F056, F082–F083, F085–F086, then F084. A blocked feature does not prevent
independently eligible backend work. F074's optional implementation follows
F089 so synthetic lyrics are in place before a live provider is introduced.
The feature list is authoritative for implementation scope and dependencies.
Existing provider, credentials, data rights, physical-device and manual gates
remain in force. F074 alone governs authorised live lyrics research; synthetic
lyrics fixtures do not grant rights to real lyrics.

## Review history and open decisions

- v0.1: all visual concepts and palettes proposed for review.
- v0.2: overall direction and appearance settings/defaults approved as above;
  individual screen compositions remain subject to owner review and refinement.
- 2026-12-29 decision addendum: equal day/night start times are rejected; use
  fixed mode instead. Preview is immediate and temporary, Apply saves, and
  Cancel restores saved settings. Preserve existing physical button mappings
  initially; use horizontal swipes and selectable tabs for subviews. The owner
  will approve individual layouts incrementally as each module is refined.
- 2026-12-29 subview addendum: the owner approved the gesture thresholds,
  direction, end behaviour, transition, view memory, touch-and-pen input and
  the F086 Spotify Playing/Devices split recorded in the
  [interaction contract](INTERACTION_GUIDELINES.md#subview-navigation-owner-approved-2026-12-29).
- Confirm actual layout, font/icon licensing and physical-device readability
  during design review. No proprietary application should be copied.
- Confirm any new contextual physical control mappings before use. Gesture
  feel on the physical touchscreen is still unverified.
- Provider access, lyrics rights, holdings, live checks, enclosure dimensions,
  brightness and sleep each retain their separate approvals. The current focus
  timer still resets on backend restart; no persistent session is approved.
