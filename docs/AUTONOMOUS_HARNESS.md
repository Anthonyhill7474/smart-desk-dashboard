# Autonomous development harness

The host harness reads the reviewed backlog and owner state, skips features
with unresolved prerequisites and assigns one feature per Codex session.
The default selector chooses the first eligible pending feature in backlog
order, not the lowest ID or a preferred milestone. The design foundations
F081, F056, F082–F083, F085–F086 and F084 are ordered first; if a foundation
is blocked, another eligible feature can proceed. Backend and integration
features retain their own dependencies and gates. `--feature` and
`--milestone` explicitly filter this same eligibility evaluation.
Both execution modes use a disposable coding checkout and a separate
verification checkout. The harness validates the assignment, protected files,
candidate diff and unchanged owner baseline before importing verified changes.
An unexpected coding, verification or handoff failure stops the batch.
A valid blocker-only handoff is recorded and the batch can continue with other
eligible features. Git checkpoints are opt-in with `--autocommit`.

## Design-aware workflow

For frontend, navigation, gesture, theme and contextual-control work, the
coding agent must read AGENTS.md, the assigned acceptance criteria, the
[design README](design/README.md), [design system](design/DESIGN_SYSTEM.md),
[interaction guidelines](design/INTERACTION_GUIDELINES.md), relevant module
specifications and cited mockup screen IDs. The README maps existing features
to modules. Before editing, the agent views the committed
[reference PNGs](design/README.md#reference-screenshots) with Codex's
`view_image` tool and surfaces conflicts with functional, architectural,
provider or approval contracts. It does not launch a browser: the coding
sandbox denies loopback binding and Chromium launch. Backend-only work does
not require unrelated module documents.

Report the design version, documents, screen IDs and PNGs, deviations, browser
checks added and outstanding manual/device acceptance. Do not claim a visual
inspection or browser result that did not happen. The agent adds browser checks
to `tests/browser/`, and the host verifier runs them through
`npm run test:e2e`; the agent cannot run them first. The verifier does not
compare application screenshots with the references or export screenshots.
Applicable frontend features require independent 1024 × 600 browser checks, including
normal and relevant loading, empty, stale, disconnected and error states,
accessibility, long content, overflow, gestures and reduced motion.
Automated screenshots are evidence, not owner approval.

`docs/design/`, agent instructions and feature requirements are protected from
autonomous candidate edits. They remain readable: both execution modes clone
the committed repository for coding and verification. Untracked or uncommitted
design files are not included. The owner must review and commit this design
package before scheduling dependent features. Existing sandbox, credential,
verification and approval controls remain unchanged. The `design` milestone
can be previewed with `--dry-run --milestone design`; F092 requires the
registered `design.visual` manual owner gate after independent evidence.
Physical-device acceptance remains separate and cannot be inferred from it.

## Native macOS setup

Native is the default. Use it for credential-free development with synthetic
identifiers, tokens, provider responses and data. It uses the existing local
Codex CLI login, .NET 10, Node 24, npm and Python 3.9 or later. Prepare the
reviewed dependencies from a clean checkout with no integration credentials
in the project or environment.

```sh
(cd frontend && npm ci)
dotnet restore backend/SmartDeskDashboard.Api.csproj
dotnet restore tests/SmartDeskDashboard.Api.Tests/SmartDeskDashboard.Api.Tests.csproj
python3 -m venv .venv
.venv/bin/python -m pip install -r requirements.txt
.venv/bin/python -m playwright install chromium
python3 scripts/autonomous_agent.py --mode native --dry-run --milestone calendar
```

Run the setup commands that are still needed. Sign in to the local Codex CLI
separately if necessary. The native preflight checks installed packages against
the reviewed npm and NuGet manifests, sandboxed Playwright Chromium and local
loopback sockets. The harness copies installed frontend packages into the
candidates and uses the repository's Python environment, default macOS
Playwright cache and reviewed packages from the default NuGet cache as a restore
fallback. Native verifier processes use a temporary home, npm offline mode and
a NuGet configuration with no remote sources. Package provisioning and changes
to approved dependencies are owner-reviewed steps outside the batch.

### Native security limits

Coding runs non-interactively with approval policy `never`, `--ignore-rules`
and the harness-defined `smartdesk` Codex permission profile (beta) instead of
`--sandbox workspace-write`. The profile:

- denies reading or writing `/Users`, `/Volumes`, `/Library/Keychains`, the
  owner's home, the project checkout and owner state, including `~/.codex`,
  `~/.ssh` and `~/.config/smart-desk-dashboard`; only the NuGet package cache
  is reopened, read-only;
- keeps the verifier policy copy, the provisioned toolchain and `/tmp`
  read-only, and writes only the disposable checkout and temporary home;
- allows loopback binding and connections; a managed network proxy refuses
  every other destination, and a refused request terminates that command.

Node installations under `/Users` are cloned into the run directory, the
Python environment is copied into the checkout (run tools as
`.venv/bin/python -m NAME`) and `/Users` entries are removed from the shell
`PATH`. The .NET test host needs `DOTNET_hostBuilder__reloadConfigOnChange=false`
and `DOTNET_SYSTEM_NET_DISABLEIPV6=1`. The harness offers one MCP server,
`smartdesk`, copied from `scripts/mcp_server.py` into the read-only policy
directory and started by Codex outside the sandbox.

Before each coding session, a self-test runs inside the same profile with
synthetic canaries: owner read and write, policy write, outbound TCP, DNS, the
proxy, a Unix socket and signalling a host process must all be refused, while
loopback and the checkout stay usable. Any other result stops the run before a
model is called. Permission profiles are beta; after upgrading Codex, run
`.venv/bin/python -m unittest discover -s tests/harness` again.

Known limits:

- The process shares your account. It can read other same-user processes'
  command lines and environments, so do not keep secrets in process environments
  during a run.
- Any service listening on loopback on this Mac is reachable, and the agent may
  listen on any local interface.
- System locations outside `/Users` (including other temporary directories,
  `/Library` and `/Applications`) remain readable.
- Keychain lookup, `open` and `launchctl submit` were refused when tested
  manually with synthetic items; the runtime self-test does not repeat them.
- The Codex CLI itself and the MCP server run unconfined with model access.

- The test profile below is allow-by-default with explicit denials, so it is
  weaker than the coding profile. Detached test processes may escape cleanup;
  they stay confined but could hold a loopback port.

### Test tools and confined verification

The `smartdesk` server offers `test_backend`, `test_frontend` and
`test_browser`. They take no arguments, allow six calls each per run, enforce
timeouts and return sanitized output. Because Chromium cannot launch under the
coding profile, they run under a separate macOS Seatbelt test profile: loopback
only, no owner files, and writes limited to the checkout and a scratch
directory. A `PASSED` result is not independent verification.

Independent verification uses a separate fresh checkout. A trusted step copies
the provisioned dependencies, then all candidate code runs under the same test
profile after its canary self-test. It fails closed if the profile cannot be
established. Fixture tests must use mocked provider responses. If a required
reference PNG is missing or cannot be viewed, stop and report
`isolation.unavailable`; do not claim it was inspected.

Owner approval and evidence files are local workflow controls. Use native only
for code you are willing to run as your development account. Never use it for
live or authorization-sensitive operations.

The owner-operated `scripts/run_dashboard.py` is not used by the coding or
verification pipeline. Its Spotify mode reads owner configuration and selects
Keychain; harness tests use synthetic stores and mock providers instead.
F079 is a separate owner/live gate for macOS Keychain and restart verification.
F080 requires a separately reviewed Linux storage decision and device check.
Updating a reviewed decision document can invalidate a previously recorded
approval fingerprint; only the owner may review and renew an approval.

## Commands

Run from the repository root with Python 3.9 or later. Status commands use no AI. A reported eligible feature has satisfied the evaluated prerequisites. A runner message identifies checks that could not be performed.

| Command options | Effect |
| --- | --- |
| `--mode native\|isolated` | Select macOS development or the optional Docker runner. Defaults to native. |
| `--status`, `--dry-run`, `--list-blocked` | Show evaluated readiness, preview the order, or list waiting items. |
| `--feature F046`, `--milestone calendar` | Restrict the selection. Dependencies still apply. |
| `--list-approvals`, `--approve ID`, `--revoke ID` | Display reviewed scope, grant or revoke a host approval. `--expires-in-days N` adds a deadline. |
| `--mode isolated --check-isolation` | Probe protected-file and synthetic credential access with no model invocation. The standalone flag also selects isolated mode. |
| `--resume-verification Fxxx` | Independently rerun checks for a committed implementation. In isolated mode, also start software verification for a pending live-only acceptance row after its owner gates are satisfied. |
| `--retain-failed-candidate` | Explicitly opt in to screened, private, unverified source retention on failure; screening cannot detect all secrets. |
| `--no-retain-failed-candidate` | Disable failure metadata and source retention. By default only metadata is retained. |
| `--verify-retained-candidate ID` | After owner review, run gate-checked independent verification in a disposable checkout, without importing or completing the candidate. |
| `--confirm-manual Fxxx [--attest-live]` | Record owner acceptance after checking the committed implementation and current automated evidence. Live gates require `--attest-live`. |
| `--clear-blocker Fxxx` | Clear a persisted structured blocker after reviewing the resolution. |
| `--init` | Create the initial plan when no plan exists. |
| `--max-iterations N --autocommit` | Run at most N coding attempts. Multi-feature runs require checkpoints. |
| `--model NAME --effort medium --timeout 1800` | Configure Codex. Defaults are `gpt-6.2-sol`, `medium` and 1,800 seconds. |
| `--output readable\|verbose\|json\|quiet` | Choose terminal presentation; persistent sanitized JSONL events are independent of this choice. |

`--autocommit` is optional for single-feature runs and manual or verification-only operations. Without it, review and commit the resulting work before resuming. When recovering work from an older harness, review and checkpoint the ready implementation first. A manual checkpoint is labelled as awaiting owner evidence. It is incomplete until the explicit owner command succeeds. The material fingerprint covers the full candidate tree except the feature status file and progress log, including tests and docs. Subsequent material changes can require re-verification and re-acceptance, including changes across modules. Review the printed acceptance criteria before confirming. No live result is inferred from automated tests.

Ready or manual-acceptance work is not automatically completed by the default
selector; use the corresponding verification or owner acceptance command after
review. Prioritization does not bypass a clean-checkout, runner, package,
approval or dependency requirement.

## Optional isolated Linux setup

The isolated adapter requires a local Docker-compatible Linux VM via `/var/run/docker.sock`. Use only an image and daemon you control. The Linux environment must support both Codex's inner sandbox and Chromium's sandbox with the existing restrictions. Using a different VM that supports both is appropriate if the installed Docker backend cannot. Do not supply privileged flags, mount the Docker socket, or turn off either sandbox. This adapter is fail-closed until the probes succeed. An unavailable or failing Docker runner leaves isolated work waiting. It does not fall back to native.

After reviewing and committing the harness and existing manifests, prepare the image from tracked files. These commands download public build dependencies only, and use no integration credentials. Check Docker Desktop licensing for your organisation if it applies.

```sh
git archive HEAD | docker build -f scripts/runner.Dockerfile -t smart-desk-runner:reviewed -
mkdir -p "$HOME/.config/smart-desk-dashboard"
docker image inspect smart-desk-runner:reviewed --format '{"image":"{{.Id}}"}' \
  > "$HOME/.config/smart-desk-dashboard/runner.json"
docker volume create smart-desk-codex-auth
docker run --rm -it --user 1000:1000 --cap-drop ALL --security-opt no-new-privileges \
  --mount type=volume,source=smart-desk-codex-auth,target=/codex-auth \
  --env CODEX_HOME=/codex-auth --env HOME=/tmp \
  --entrypoint codex smart-desk-runner:reviewed login --device-auth
python3 scripts/autonomous_agent.py --mode isolated --check-isolation
```

Device login is a one-time owner operation before unattended runs and may require workspace permission. Use the dedicated volume only for Codex authentication. Leave the host's Codex configuration, MCP connectors, SSH, Keychain and integration tokens outside the image and mounts. The Codex CLI and its authentication volume have network access. Model-generated commands are also subject to Codex's inner sandbox with shell networking disabled. The offline verifier has no access to the authentication volume. Do not use a host reachable from the VM that offers unprotected credential or decision endpoints. See [Codex authentication](https://learn.chatgpt.com/docs/auth?surface=cli), [Codex sandboxing](https://learn.chatgpt.com/docs/agent-approvals-security?surface=cli), [Docker bind mounts](https://docs.docker.com/engine/storage/bind-mounts/) and [Docker networking](https://docs.docker.com/engine/network).

The harness checks the image and does not pull it. The owner recipe installs the exact lockfile packages with `npm ci` in `/opt/frontend`, the existing NuGet manifests with `dotnet restore`, and Playwright from `requirements.txt` in `/opt/venv`. Cached dependencies are reused. For a new dependency, record its exact approved name/version in the relevant manifest and lockfile, review and checkpoint those changes, rebuild the reviewed image and repeat the isolation check. For npm the safe manual manifest update from `frontend/` is `npm install --save-exact PACKAGE@VERSION` or add `--save-dev` for tooling, followed by `npm ls PACKAGE --depth=0`. For NuGet add the pinned PackageReference to its project and verify with `dotnet restore PROJECT`. For unchanged manifests there is no additional checkpoint. These are owner operations. A coding agent cannot request arbitrary host commands. The isolated runner probes synthetic protected host files, the Git and policy mounts, Codex sandbox behavior and the verifier network namespace before a batch. A passing probe applies to that runner and configuration. Keep owner state, app credentials and the host Codex login outside the mounted checkouts. The coding container receives only its dedicated Codex login volume. A recorded blocker remains skipped until evaluated readiness or a reviewed decision changes, or the owner uses `--clear-blocker`.

## Trust and records

The host maintains `~/.config/smart-desk-dashboard/`.

| File | Purpose |
| --- | --- |
| `config.json` | Owner's configuration identifiers and readiness flags. |
| `approvals.json` | Unique record ID, scope, feature, fingerprint, timestamps and revocation. |
| `evidence.json` | Automated check results and revision-bound owner attestations. |
| `blockers.json` | Structured blocker IDs and retry fingerprints. |
| `runner.json` | Owner-selected immutable local image ID. |
| `last-run.json` | Machine-readable summary of the last execution. |

Run owner commands from an owner-controlled session on a reviewed checkout
with untrusted jobs stopped. Grant or revoke each decision explicitly. The
native scheduler accepts reviewed design and fixture decisions as workflow
inputs. Native execution cannot run features carrying real configuration or
authorization prerequisites, live acceptance rows, the optional authorized
lyrics research or Linux ARM64 artifact checks. Owner-reviewed live execution
is separate from both modes. For live-only rows the owner first reviews and
authorizes access, then runs isolated credential-free regressions with
`--resume-verification` and records the live result with
`--mode isolated --confirm-manual Fxxx --attest-live`. The command records an
attestation and checks gates and current isolated evidence. It does not make
a provider request or independently authenticate the caller. If the host
cannot protect the live operation or the isolated probes fail, leave the live
row pending and continue eligible native work. See [Integration setup](INTEGRATION_SETUP.md).

The verifier runs existing .NET build, VSTest, HTTP smoke, TypeScript/Vite, Node and Playwright checks based on established foundation features. Fixture-specific assertions belong in those suites. Production and ARM64 handlers add same-origin HTTP and SignalR checks, publishing and artifact inspection. Tests and build code can influence their results, so owner review remains necessary for correctness and any live use. Verification failures stop the batch without importing the failed candidate. The summary records checked stages and safe failure categories. A failed container result never becomes acceptance evidence. The standalone verification script remains available for explicitly owner-reviewed local execution.

## Candidate protection and observability

The shared policy in `scripts/protection.py` is used for candidate inspection,
checkpoints and the generated coding prompt. Application code and tests,
`README.md`, implementation documentation, frontend/backend manifests and
application scripts under `scripts/app/` and `scripts/deployment/` are allowed.
The root `requirements.txt` remains protected because it provisions the
independent Playwright verifier; an application-specific manifest belongs in
an application directory. Governance, decisions, prompts, harness code and
tests, verifier and approval logic, Git metadata, `.gitattributes` and
`.gitmodules` are protected. Feature definitions and gates remain unchanged;
only the assigned status and appended progress are accepted.

Root `.gitignore` changes must append to existing rules. The harness enumerates
candidate files independently of the candidate's ignore rules, using the
owner baseline ignore policy to exclude existing generated outputs and
provisioned dependencies. It rejects additions that newly ignore a tracked or
candidate file. Protected and potential credential paths are inspected even
when previously ignored, apart from known generated directories and caches.
Existing ignored output directories are not inspected as
source and must not be used to hold candidate changes. Nested ignore files
are protected. Path checks are workflow safeguards, not an operating-system
security boundary against same-user code.

Codex runs with structured output. The readable default presents timestamps,
session settings, lifecycle events, allowed command and message literals,
file-change counts, exit codes, measured durations and numeric usage when
available. `verbose` adds more allowlisted output, `json` emits JSONL and
`quiet` limits activity chatter. The persistent JSONL contains the same
sanitized events regardless of terminal mode. No private reasoning is shown.
Arbitrary messages, commands, file names and tool output are withheld; only
exact, safe allowlisted literals, bounded result lines and the progress
updates described below are displayed.

### Progress updates

The coding prompt asks the agent for a one-line `PROGRESS:` message at
meaningful milestones. These appear as `coding: progress` events, alongside a
`Plan 2/5 done; next: ...` line when the CLI reports its plan. No extra model
call is made; the cost is a short prompt paragraph and a few output lines.

This is the one place model-written text is stored and shown. A line is
replaced with `[update withheld]` when it is over 200 characters, is not plain
ASCII (common quotes and dashes are normalised), or resembles code, a URL,
email address, absolute path, long identifier or credential. Unmarked messages
stay withheld, and at most 40 updates are kept per session. Pattern screening
cannot recognise every secret, such as a short password written as ordinary
words, so treat session logs as private.

The readable view lists progress, lifecycle and token events, allowlisted
commands, file-change counts and errors. It omits other per-tool lines, which
remain in the log and in `verbose` and `json` output. `quiet` shows no
progress updates.
Preparation, coding and independent verification emit 30-second heartbeats
while their subprocesses run, with remaining stage timeout and observed
file-change counts when available. Quiet mode suppresses terminal heartbeats,
but they remain in the session log.

Each build and test command has a 600-second limit. A command that exceeds it,
or is interrupted, is killed together with all its descendants, including
servers and browsers in separate process groups. The stage is then reported as
`timed out`, which is distinct from a `failed` test or build.

Logs are created with owner-only permissions under
`~/.config/smart-desk-dashboard/session-logs/`; their path is shown at start
and end. Protected-file diagnostics name trusted tracked paths, but withhold
untrusted paths that could themselves contain secrets. Never put credentials
or sensitive configuration in filenames. Token counts are shown only when
the CLI supplies them.

## Failed candidate recovery

Disposable checkouts are deleted on both success and failure.

Do not edit the original checkout while a run is in progress, including through
another editor or agent session. Any uncommitted change there stops the run
before import or commit; the change is left untouched. A candidate retained from
such a run can only be verified while its original base is still HEAD. By default, a
failed coding attempt retains only its feature ID, baseline commit and changed
file count under an owner-only `~/.config/smart-desk-dashboard/candidates/ID/`
directory. This metadata contains no file names or source and **cannot recover
the implementation**. Use `--no-retain-failed-candidate` to disable it.

`--retain-failed-candidate` explicitly opts in to recoverable source retention.
The harness first screens candidate paths, file types, sizes and common secret
patterns. Protected paths, binary content or detected sensitive content prevent
source retention; metadata remains. This screening is conservative but cannot
guarantee detection of unknown secrets or private data. Opt in only when the
candidate environment contains synthetic data and you accept that risk. A pattern
match is ignored only when its whole line is already committed in the same file at
the baseline (synthetic test fixtures); private-key headers are never ignored. A
new, edited or additionally copied line is therefore refused even if its value is
synthetic. A refusal prints a fixed reason, stored as `retention_failure` in the
execution record, naming the file only if it is already tracked and giving the
candidate's matching line numbers, never their content.
Retained files use owner-only permissions and are untrusted; they are not logs.
Source files are stored without executable permissions. No retained code is
executed, applied, committed or marked verified as part of retention.
Retention is skipped if process or container cleanup cannot be confirmed.
Native process-group cleanup cannot guarantee termination of a same-user
process that deliberately detaches itself. SIGINT and SIGTERM trigger cleanup;
SIGKILL, power loss and similar abrupt termination cannot preserve a candidate.

Review the manifest and files as text or with suitable non-executing tools.
After reviewing the candidate and all test/build scripts, run the following
explicit command only if you accept that verification executes candidate code:

```sh
python3 scripts/autonomous_agent.py --mode native --verify-retained-candidate ID
```

Replace `ID` with the printed candidate directory name. The original base must still be HEAD and the checkout clean. The harness
rechecks paths, hashes, feature handoff, dependencies and owner gates, then
runs the normal independent checks in a disposable checkout. Success records
no acceptance evidence, changes no feature status and imports nothing. If
appropriate, the owner can separately review and apply the changes, checkpoint
a `ready` implementation, and use `--resume-verification Fxxx` to establish
normal evidence. A failed or protected-path candidate must first be reconciled
and reviewed; the verification command will not bypass policy. Metadata-only
records cannot be verified or promoted. Retained source may consume up to 64 MiB
per candidate, and both records and logs persist until manually removed. After
review, replace `ID` below with the specific printed directory name to remove
that candidate; review the target before confirming the interactive removal:

```sh
rm -ri "$HOME/.config/smart-desk-dashboard/candidates/ID"
```

## Schema

The six original fields are unchanged. The optional `milestone` uses a named group. `gates` uses registered identifiers, with no shell commands, secrets, or free-text tool configuration. Existing completed F001–F041 are unchanged.

```json
{
  "id": "F042",
  "name": "Authorize Spotify playback access",
  "description": "Implement and test the approved authorization flow with fixtures",
  "dependencies": ["F040", "F041"],
  "acceptanceCriteria": ["Exercise a synthetic callback"],
  "status": "pending",
  "milestone": "spotify",
  "gates": {
    "approvals": ["spotify.oauth.pkce", "spotify.token-storage"],
    "packages": ["toolchains", "dotnet.manifests", "frontend.locked", "browser.playwright"],
    "verification": ["fixtures"]
  }
}
```

Other supported arrays are `config`, `authorization`, `resources`, `optIn` and `manual`. Manual and live IDs are bound to their assigned feature. Omitted metadata adds no gate. The order is the plan array order. Only independently complete dependencies count. A missing gate never changes a pending status to blocked. Legacy `ready` indicates an unfinished independent verification handoff. Checkpoints you create yourself must preserve the reviewed policies, feature statuses and acceptance criteria.

## Roadmap gates

| Features | Readiness and evidence |
| --- | --- |
| F040–F041 | Complete credential-free foundations. |
| F042–F044 | F042 requires PKCE and token storage approval. F042–F044 use fixtures. |
| F045 | Spotify config, live approval, confirmed access and owner-attested live evidence. |
| F046–F050 | F046–F047 use mock data. F048 requires Google OAuth/read-only approval. F049 uses fixtures. F050 requires separate live approval, access and acceptance. |
| F051–F054 | F051–F052 use mocks. F053 requires provider approval. F054 requires location/config readiness, authorized access and live acceptance. |
| F055–F057 | Local tasks, preferences and mock calendar summary. |
| F058–F061 | F058–F059 use synthetic data. F060 requires schema and read-only authorization approval with a synthetic mapping in code and tests. F061 requires separate account authorization, live approval, confirmed resource access and acceptance. |
| F062–F066 | F062–F063 use mock data. F064 requires provider approval. F065 requires live approval, access and acceptance. F066 requires opt-in. |
| F067–F069 | Separate owner approvals for navigation, existing-layout accessibility and simulated controls. |
| F070–F073 | F070 can run natively. F071–F073 require isolated ARM64 artifact checks plus any publishing approvals. |
| F074 | Explicit opt-in plus authorized lyrics rights and provider access. |
| F075 | Regression, production and ARM64 checks, revision-bound owner software acceptance and separate live results or connected-release limitations. |

## First native batch

After owner review and a clean checkpoint, preview the calendar milestone.
Run F046 as a single feature first and review the independent verification
and Git diff. If F046 completes, F047 is the next credential-free calendar
feature. Use a manual checkpoint after each run or pass `--autocommit` if you
want a multi-feature batch.

```sh
python3 scripts/autonomous_agent.py --mode native --dry-run --milestone calendar
python3 scripts/autonomous_agent.py --mode native --feature F046
# Alternative when ready to checkpoint eligible features automatically
python3 scripts/autonomous_agent.py --mode native --milestone calendar --max-iterations 2 --autocommit
```
