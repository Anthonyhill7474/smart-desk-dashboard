
# Smart Desk Dashboard — Engineering Instructions

## Source of Truth

Read the following before implementing any changes:

- docs/PROJECT_SPEC.md
- .agent/feature_list.json, when available
- .agent/progress.md, when available

Do not invent product requirements.

## Technology Stack

- React
- TypeScript
- Vite
- ASP.NET Core / .NET 10
- Raspberry Pi OS
- Python 3 for agent orchestration only

## Architecture Rules

- Maintain clear frontend and backend boundaries.
- Keep application logic independent of physical hardware.
- Access hardware through interfaces.
- Use dependency injection for hardware implementations.
- Support simulated and physical hardware providers.
- Prefer simple, maintainable solutions.
- Avoid unnecessary dependencies and infrastructure.

## Implementation Rules

- Implement one feature per autonomous coding session.
- Respect the feature dependency order.
- Avoid unrelated refactoring.
- Do not introduce breaking changes without documenting them.
- Do not modify secrets, credentials or system configuration.
- Do not push changes to remote repositories.

## Testing Requirements

- Write tests for application and hardware abstraction logic.
- Test simulated hardware events.
- Verify frontend and backend builds.
- Run relevant automated tests before completing a feature.
- Never weaken or remove tests to make a feature pass.
- Distinguish simulation results from physical hardware results.

## Progress Tracking

After every implementation session:

- Record the implemented feature.
- Record files changed.
- Record test commands and results.
- Record unresolved issues.
- Update feature status only when acceptance criteria pass.

## Human Approval Required

Stop and request approval when:

- Major architectural changes are required.
- Product requirements are ambiguous.
- Physical hardware verification is required.
- External paid services are required.
- System permissions or security settings need modification.

# Smart Desk Dashboard — Engineering Instructions

## Source of Truth

Read the following before implementing any changes:

- docs/PROJECT_SPEC.md
- .agent/feature_list.json, when available
- .agent/progress.md, when available

Do not invent product requirements.

## Technology Stack

- React
- TypeScript
- Vite
- ASP.NET Core / .NET 10
- Raspberry Pi OS
- Python 3 for agent orchestration only

## Architecture Rules

- Maintain clear frontend and backend boundaries.
- Keep application logic independent of physical hardware.
- Access hardware through interfaces.
- Use dependency injection for hardware implementations.
- Support simulated and physical hardware providers.
- Prefer simple, maintainable solutions.
- Avoid unnecessary dependencies and infrastructure.

## Implementation Rules

- Implement one feature per autonomous coding session.
- Respect the feature dependency order.
- Avoid unrelated refactoring.
- Do not introduce breaking changes without documenting them.
- Do not modify secrets, credentials or system configuration.
- Do not push changes to remote repositories.

## Testing Requirements

- Write tests for application and hardware abstraction logic.
- Test simulated hardware events.
- Verify frontend and backend builds.
- Run relevant automated tests before completing a feature.
- Never weaken or remove tests to make a feature pass.
- Distinguish simulation results from physical hardware results.

## Progress Tracking

After every implementation session:

- Record the implemented feature.
- Record files changed.
- Record test commands and results.
- Record unresolved issues.
- Update feature status only when acceptance criteria pass.

## Human Approval Required

Stop and request approval when:

- Major architectural changes are required.
- Product requirements are ambiguous.
- Physical hardware verification is required.
- External paid services are required.
- System permissions or security settings need modification.

## Unattended harness sessions

Use the assigned feature and the gate already recorded in the reviewed
backlog. If a new owner decision, dependency or permission is required,
end the session with the structured blocker file described in
`.agent/prompts/coding.md`. Keep the working tree unchanged apart from
that report. Owner approvals, live checks and manual acceptance are host-side
operations and cannot be performed by a coding agent.

The harness permits application scripts under `scripts/app/` and
`scripts/deployment/`. Harness, verification and governance files remain
owner-controlled. Root `.gitignore` changes may only append rules that do
not conceal candidate files or tracked paths. See `docs/AUTONOMOUS_HARNESS.md`
for inspection, logging and unverified-candidate recovery.

## Product design

For user-facing, navigation, gesture, theme or contextual-control changes,
read the assigned acceptance criteria, `docs/design/README.md`,
`docs/design/DESIGN_SYSTEM.md`, `docs/design/INTERACTION_GUIDELINES.md`,
the relevant module specifications and the cited mockup screen IDs before
editing. Consult `docs/design/ENCLOSURE.md` only for enclosure work. Backend-only
work need not read unrelated module designs. The direction is approved; each
screen remains subject to its recorded approval status. Resolve conflicts with
functional, architectural or security requirements before changing code.

Inspect cited screens before editing by viewing the committed 1024 × 600
PNGs, `docs/design/references/paper/<screen-id>.png` and
`docs/design/references/carbon/<screen-id>.png`, with the image viewing tool.
Autonomous coding sessions must not launch Chromium or another browser; this
does not require rendering the mockup HTML. The PNGs show static normal states
only. Take Midnight colours, other states and interactions from the written
specifications. Use the `isolation.unavailable` blocker only if a required PNG
is missing or cannot be viewed.

Preserve global physical mappings, backend-authoritative application
navigation, existing approval gates and Production simulator restrictions.
Do not copy proprietary interfaces or infer live-service permission from a
mockup. Use synthetic data. Changes to protected design documents require
owner review and are not permitted in autonomous coding sessions.

For applicable frontend work, require independent 1024 × 600 browser checks
of normal and relevant loading, empty, stale, disconnected and error states,
long content, clipping, touch targets, keyboard access, gesture conflicts and
reduced motion. The independent host verifier renders and runs these checks:
add them to the `tests/browser/` suite run by `npm run test:e2e`. Where the
harness offers its `test_browser` tool, coding sessions also run that suite
through it before handoff; this does not replace independent verification or
count as visual inspection. Record the
design version, documents, screen IDs and reference PNGs consulted,
deviations, checks added, and outstanding owner/device acceptance. Viewing a
reference is not inspecting the implemented UI: never claim a visual
inspection or browser result that did not happen. Use the structured blocker
if a required reference or decision is unavailable.
