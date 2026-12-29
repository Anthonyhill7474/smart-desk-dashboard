# Owner integration setup

Use native macOS development for fixture-based implementation, including
F042–F044, after any required design approvals. Both harness modes use
synthetic inputs for development and automated verification. Native runs
share the owner account and do not provide a secure credential boundary.
Run live checks only in a separately reviewed application and an
owner-controlled environment that protects credentials and approval records.
If that environment or the probed isolated verifier is unavailable, leave
the live gate open and continue fixture work. [Autonomous harness](AUTONOMOUS_HARNESS.md)

## Configuration and credential storage

Use `~/.config/smart-desk-dashboard/config.json` for non-secret identifiers and readiness flags. The example file contains placeholders. Keep private schemas and provider settings outside the repository. Host approvals and evidence live in `approvals.json` and `evidence.json` in the same directory. These are local workflow records. Use the CLI to record decisions explicitly. Work under the same account cannot establish their authenticity by file permissions alone. [Example configuration](../config/owner-config.example.json)

Confidential client credentials, API keys, access tokens and refresh tokens require a separate platform strategy. On macOS, consider an application-specific Keychain item with access restricted to the reviewed backend. On Raspberry Pi OS, evaluate systemd encrypted service credentials for static inputs and a protected, app-writable service credential store for rotating OAuth tokens. `LoadCredentialEncrypted=` exposes a read-only runtime credential and is unsuitable as a writable refresh-token database. Approve and document exact Keychain service names and Linux paths during each authorization design. This harness does not access either store. Keep real credentials and private responses out of prompts, command output, Git, fixtures and browser data. [Apple Keychain Access](https://support.apple.com/guide/keychain-access/what-is-keychain-access-kyca1083/mac) · [systemd service credentials](https://www.freedesktop.org/software/systemd/man/260/systemd.exec.html)

For pending providers, `calendar.configured`, `weather.configured`, `sheets.configured` and `markets.configured` are Boolean owner readiness flags in the same JSON file, for example `"weather": {"configured": true}`. Set a flag only after the provider-specific backend configuration has been reviewed and prepared. These flags attest preparation. Account authorization and live results have separate commands. Provider-specific names and credential locations will be finalized by their approved implementation. Merge new top-level keys into the existing JSON.

Approval commands print their exact scope. For an approval requesting a reviewed decision file, commit `docs/decisions/<approval-id>.md` with only the non-sensitive decision, such as the approved provider and plan. For a private schema, describe the mapping contract using synthetic identifiers and keep the real worksheet and mappings private.

## Spotify (F040–F045)

**Already registered.** The owner registered **Smart Desk Dashboard** for the Spotify Web API and privately retained its Client ID. Keep the exact registered callback:

```text
http://127.0.0.1:5080/api/integrations/spotify/callback
```

Spotify documents loopback IP redirects over HTTP and a PKCE flow without a Client Secret. The proposed playback scopes are `user-read-playback-state` and `user-modify-playback-state`. Confirm the app's Personal tier, account eligibility and an existing authorized playback device in the Developer Dashboard. Personal tier requires Premium for the owner and has account quotas and rate limits. [Developer Dashboard](https://developer.spotify.com/dashboard) · [Redirect rules](https://developer.spotify.com/personal/documentation/web-api/concepts/redirect_uri) · [PKCE](https://developer.spotify.com/personal/documentation/web-api/concepts/authorization-code-pkce-flow) · [Scopes](https://developer.spotify.com/personal/documentation/web-api/concepts/scopes) · [Access tiers](https://developer.spotify.com/personal/documentation/web-api/concepts/access-tiers)

If the Client ID and callback are already configured, leave the file in place and use the status command below. For a new setup, create the configuration file if absent, then open it in your local editor. Replace the Client ID placeholder privately. If the file already exists, add or update only the `spotify` section and keep the other top-level sections. Save valid JSON with one comma between sections.

```sh
mkdir -p "$HOME/.config/smart-desk-dashboard"
config="$HOME/.config/smart-desk-dashboard/config.json"
if [ ! -e "$config" ]; then
  (umask 077 && cp config/owner-config.example.json "$config")
fi
code "$config"
python3 scripts/autonomous_agent.py --mode native --status --feature F045
```

Expected Spotify object after editing, with the value below standing in for the private Client ID:

```json
{
  "spotify": {
    "client_id": "REPLACE_WITH_SPOTIFY_CLIENT_ID",
    "redirect_uri": "http://127.0.0.1:5080/api/integrations/spotify/callback"
  }
}
```

The F045 status reports a missing or invalid `spotify.local` without printing the value. Its other gates can remain outstanding independently. F042 requires two architecture approvals. Review the platform token storage design in `docs/decisions/spotify.token-storage.md` before the second approval.

```sh
python3 scripts/autonomous_agent.py --list-approvals
python3 scripts/autonomous_agent.py --approve spotify.oauth.pkce
python3 scripts/autonomous_agent.py --approve spotify.token-storage
python3 scripts/autonomous_agent.py --dry-run --milestone spotify
python3 scripts/autonomous_agent.py --mode native --feature F042 --autocommit
python3 scripts/autonomous_agent.py --mode native --feature F043 --autocommit
python3 scripts/autonomous_agent.py --mode native --feature F044 --autocommit
```

The backend contract is `Integrations:Spotify:ClientId`,
`Integrations:Spotify:RedirectUri` and `Integrations:Spotify:Provider`.
Their environment equivalents are `Integrations__Spotify__ClientId`,
`Integrations__Spotify__RedirectUri` and `Integrations__Spotify__Provider`.
F042–F044 implement this contract and use synthetic configuration in tests.
From the repository root, start the owner-reviewed application in mock mode
or explicitly select Spotify:

```sh
.venv/bin/python scripts/run_dashboard.py
.venv/bin/python scripts/run_dashboard.py --mode spotify
```

The second command reads the existing owner file and supplies the Client ID
and exact callback only to the backend. It selects macOS Keychain storage;
Linux persistent authorization is unavailable until separately approved.
For authorization, restart recovery, disconnect, Keychain review and
limitations see [Spotify authorization](SPOTIFY_AUTHORIZATION.md).
The launcher reports missing dependencies or occupied ports without installing
packages or stopping an unrelated listener. If Spotify configuration is
invalid, privately correct the existing `spotify` object. An integration
`error` indicates credential-store access or removal failed; inspect Keychain
access locally without displaying the credential. Process output is restricted
to safe milestones and fixed error messages rather than arbitrary application
logs.

Calendar F048 and Sheets F060 can reuse F076's storage contract after their
own OAuth designs are approved. Their existing dependency definitions are
unchanged; the legacy-backlog integrity test requires those definitions to
remain intact. Review F076 before implementing either authorization flow.

Before any live-only checkpoint, run `python3 scripts/autonomous_agent.py --mode isolated --check-isolation`. The harness runs only the software regressions for live rows. For F045 first approve the live scope, authorize through the reviewed application, then attest confirmed access. After the harness records passing regressions, check authorization and refresh, metadata, playback actions, a device-unavailable result, and disconnect/reauthorization. Accept only the revision you reviewed. Do not include private content in evidence.

```sh
python3 scripts/autonomous_agent.py --approve spotify.live
# After authorizing through the reviewed backend and confirming the account/device:
python3 scripts/autonomous_agent.py --approve spotify.access
python3 scripts/autonomous_agent.py --mode isolated --resume-verification F045 --autocommit
# After completing all live checks:
python3 scripts/autonomous_agent.py --mode isolated --confirm-manual F045 --attest-live --autocommit
```

F079 separately records Keychain access and restart acceptance. After its
dependencies and isolated software verification are complete, the owner can
review `oauth.live` and `oauth.access` using the existing approval workflow
and attest the live result with `--confirm-manual F079 --attest-live`.
F080 remains blocked on a separate Linux storage decision and device check.

## Google Calendar (F046–F050)

F046–F047 need no account. For F048 review a Google Cloud project, enable Calendar API, choose an OAuth client type, and approve consent, audience, callback and token storage. A Desktop OAuth client's loopback behavior is documented by Google. The implementation decision must specify the selected flow and callback before registration. Consider `calendar.calendarlist.readonly` and `calendar.events.readonly` for the intended read-only access. F048–F049 use fake authorization and fixtures. For F050 configure the approved backend privately, set the harness readiness flag and use a Google account with the selected calendar. Check Google Cloud quotas, consent/verification requirements and any billing conditions for the chosen project. [Google Cloud Console](https://console.cloud.google.com/) · [Installed app OAuth](https://developers.google.com/identity/protocols/oauth2/native-app) · [Calendar scopes](https://developers.google.com/workspace/calendar/api/auth) · [Calendar quotas](https://developers.google.com/workspace/calendar/api/guides/quotas)

```sh
python3 scripts/autonomous_agent.py --approve calendar.oauth.readonly
python3 scripts/autonomous_agent.py --dry-run --milestone calendar
# After F049 and owner-authorized access to the selected calendar:
python3 scripts/autonomous_agent.py --approve calendar.live
python3 scripts/autonomous_agent.py --approve calendar.access
python3 scripts/autonomous_agent.py --mode isolated --resume-verification F050 --autocommit
python3 scripts/autonomous_agent.py --mode isolated --confirm-manual F050 --attest-live --autocommit
```

## Weather (F051–F054)

F051–F052 use fixtures. For F053 approve a provider and plan after reviewing Melbourne coverage, forecast data, attribution, permitted caching, failure modes and request limits. No provider, key, OAuth scope or callback is selected. Open-Meteo publishes a non-commercial free tier with limits and no uptime guarantee. OpenWeather One Call publishes free daily usage followed by usage charges, with separate plan options. Read the selected plan before registering. Keep any required API key in the approved platform store. For F054 configure the approved backend and location, set the readiness flag and check live data, attribution and stale/offline behavior. [Open-Meteo pricing](https://open-meteo.com/en/pricing) · [OpenWeather developer guide](https://openweathermap.org/guide)

```sh
python3 scripts/autonomous_agent.py --approve weather.provider
python3 scripts/autonomous_agent.py --dry-run --milestone weather
python3 scripts/autonomous_agent.py --approve weather.live
python3 scripts/autonomous_agent.py --approve weather.access
python3 scripts/autonomous_agent.py --mode isolated --resume-verification F054 --autocommit
python3 scripts/autonomous_agent.py --mode isolated --confirm-manual F054 --attest-live --autocommit
```

## Productivity (F055–F057)

Priorities, safe preferences and the mock calendar summary are local. No account, paid service, credentials, OAuth scopes or redirect is required. Use synthetic tasks and the project storage defaults until the feature documents its supported settings.

```sh
python3 scripts/autonomous_agent.py --dry-run --milestone productivity
```

## Google Sheets fitness (F058–F061)

F058–F059 use synthetic data. For F060 approve the private worksheet mapping, dates, columns and metrics, plus a read-only flow and token storage. Enable Sheets API in the approved project. Review `spreadsheets.readonly`, which can read authorized spreadsheet files across the user's access and cannot limit access to one worksheet. The approved flow determines the OAuth client, callback and exact scope. F060 uses fake authorization and synthetic mappings based on the reviewed schema decision. For F061 authorize the selected resource privately, set the readiness flag and check the selected sheet and calculated results without sharing private values. Check Google project quotas and consent requirements. [Google Cloud Console](https://console.cloud.google.com/) · [Sheets scopes](https://developers.google.com/workspace/sheets/api/scopes) · [Sheets API limits](https://developers.google.com/workspace/sheets/api/limits)

```sh
python3 scripts/autonomous_agent.py --approve sheets.schema
python3 scripts/autonomous_agent.py --approve sheets.oauth.readonly
python3 scripts/autonomous_agent.py --mode native --dry-run --milestone fitness
# After F060 and separately reviewed owner authorization:
python3 scripts/autonomous_agent.py --approve sheets.account
python3 scripts/autonomous_agent.py --approve sheets.live
python3 scripts/autonomous_agent.py --approve sheets.access
python3 scripts/autonomous_agent.py --mode isolated --resume-verification F061 --autocommit
python3 scripts/autonomous_agent.py --mode isolated --confirm-manual F061 --attest-live --autocommit
```

## Investments (F062–F066)

F062–F063 use synthetic quotes. For F064 approve a market-data provider, plan, coverage, currency, delay, cache permissions, attribution, limits and cost. No provider-specific config names, OAuth scope or redirect are selected. For example, Alpha Vantage documents a free key and request limits, with some feeds subject to paid access and entitlements. Keep provider credentials in the approved platform store. F065 uses owner-selected public symbols and the configured backend. F066 is optional and requires a decision on entry or import, privacy and valuation. Brokerage access is outside the roadmap. [Alpha Vantage support and entitlements](https://www.alphavantage.co/support/)

```sh
python3 scripts/autonomous_agent.py --approve markets.provider
python3 scripts/autonomous_agent.py --dry-run --milestone investments
python3 scripts/autonomous_agent.py --approve markets.live
python3 scripts/autonomous_agent.py --approve markets.access
python3 scripts/autonomous_agent.py --mode isolated --resume-verification F065 --autocommit
python3 scripts/autonomous_agent.py --mode isolated --confirm-manual F065 --attest-live --autocommit
# If opting in to manual holdings:
python3 scripts/autonomous_agent.py --approve holdings.opt-in
```

## Dashboard customization (F067–F069)

Approve navigation and the existing-layout accessibility and control conventions. Keep global controls and simulator restrictions as specified. These features need no account, API configuration, OAuth callback or paid subscription. A substantial interaction or visual redesign requires a separate decision.

```sh
python3 scripts/autonomous_agent.py --approve dashboard.navigation
python3 scripts/autonomous_agent.py --approve dashboard.accessibility
python3 scripts/autonomous_agent.py --approve dashboard.controls
python3 scripts/autonomous_agent.py --dry-run --milestone dashboard
```

## Linux ARM64 packaging (F070–F073)

F070 hosts the built app in ASP.NET Core. F071 requires selecting framework-dependent or self-contained publishing and reviewing target dependencies. Framework-dependent needs a compatible ASP.NET Core runtime installed on the target. Self-contained carries the .NET runtime and still needs compatible native dependencies. F072 tests software release and rollback. F073 drafts service and kiosk configuration. No external account, callback, device configuration or physical hardware verification is required for these software checks. [Microsoft publishing modes](https://learn.microsoft.com/en-us/dotnet/core/deploying/) · [Raspberry Pi OS](https://www.raspberrypi.com/documentation/computers/os.html)

```sh
# Choose one mode after reviewing runtime assumptions:
python3 scripts/autonomous_agent.py --approve linux.publish-mode --decision framework-dependent
python3 scripts/autonomous_agent.py --mode isolated --dry-run --milestone packaging
```

## Optional lyrics research (F074)

Opt in separately from playback. Review an authorized provider's actual availability, rights, display terms, costs and quotas before approving access. No lyrics provider, callback, scope or credentials are selected. Use synthetic fixtures after approval.

```sh
python3 scripts/autonomous_agent.py --approve lyrics.opt-in
python3 scripts/autonomous_agent.py --approve lyrics.rights
python3 scripts/autonomous_agent.py --mode isolated --dry-run --feature F074
```

## Final software acceptance (F075)

Review the software build and packaging evidence, review the dashboard at 1024 × 600, and document missing live checks as connected-release limitations. These checks require no new account or credential. Record the acceptance of the software revision. Physical Pi execution and resources, electrical behavior and the physical touchscreen remain device work.

```sh
python3 scripts/autonomous_agent.py --mode isolated --dry-run --feature F075
python3 scripts/autonomous_agent.py --mode isolated --feature F075 --autocommit
# If automated evidence later goes stale, run --mode isolated --resume-verification F075 --autocommit.
python3 scripts/autonomous_agent.py --mode isolated --confirm-manual F075 --autocommit
```
