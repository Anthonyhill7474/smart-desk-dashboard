# Historical planning prompt — design integration

This v0.1 proposal is retained for review history. It is not an active
implementation instruction; the authoritative current workflow and approval
status are in `AGENTS.md` and `docs/design/README.md`.

You are working in smart-desk-dashboard. Inspect AGENTS.md, docs/PROJECT_SPEC.md, docs/ARCHITECTURE.md, the current .agent/feature_list.json and progress, and the proposed docs/design pack. Do not modify source, protected files, approvals, credentials, existing completed feature IDs or statuses. Do not implement features yet.

Report:
1. Screen IDs, routes/components currently serving each module, and corresponding existing features.
2. Conflicts between current implementation and design concepts (including accessibility, swipe gesture conflicts with sliders/vertical scrolling, and backend-authoritative controls).
3. A minimal owner-reviewable backlog proposal: shared visual design system; local module subview/gesture framework; Spotify redesign and synthetic synchronized lyrics UI; design refinements for Home and individual modules; final visual review at 1024×600. Reuse existing pending view features where appropriate; do not duplicate functionality. Keep live lyrics research/rights as F074 gate and keep real credentials out of tests.
4. Exact proposed dependencies, testable acceptance criteria, and suggested placement in milestones. Use the actual current schema and next free IDs only in the proposal. Explain how to avoid blocking unrelated modules.
5. Show a minimal AGENTS.md/README/project-spec documentation diff referencing owner-approved design rules. If the harness protects planning files, recommend a separate owner-controlled commit after review.

The owner's general direction approval does not approve every screen or
authorize implementation during the planning session. Later coding sessions
follow the reviewed feature list and current harness instructions.
