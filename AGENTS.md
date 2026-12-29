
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
