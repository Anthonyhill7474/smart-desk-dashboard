# Historical design addendum — incorporated into AGENTS.md

The owner approved the general direction, not every screen. The authoritative
mandatory instructions are now in `AGENTS.md` and the current design README;
this v0.1 addendum is retained as review history, not a separate approval.

## Product design rules
Before any user-facing frontend, navigation, gesture, theme, control mapping or enclosure change:
1. Read `docs/design/README.md` (verify approval status), `docs/design/DESIGN_SYSTEM.md`, `docs/design/INTERACTION_GUIDELINES.md`, and `docs/design/modules/<module>.md` as relevant; for enclosure work also read `docs/design/ENCLOSURE.md`.
2. Inspect the corresponding approved 1024×600 concept in `docs/design/mockups/index.html` (use screen query). Do not infer approval from file existence. If browser access or design approval is unavailable, report it and stop before substantial redesign.
3. Preserve current architectural contracts, completed features, provider gates, security controls, backend-authoritative state, global physical mappings and production simulator gating. A design document cannot authorize live access.
4. Implement only feature scope explicitly approved. Do not add placeholder real data, recreate proprietary interfaces, introduce unapproved functionality, or modify protected plan/decision files. Report design conflicts rather than silently changing the design.
5. Verify the relevant screen at 1024×600 with browser tests: normal and applicable empty/error/stale states, long content, focus, touch target sizing, gesture conflicts, reduced motion, and no overlap/clipping. Save non-sensitive fixture screenshots with the feature report and record the design version, screen ID, tests, and deviations in progress notes.
6. If substantial design deviations are needed, request owner approval before implementation. Preserve mock and spec version history.
