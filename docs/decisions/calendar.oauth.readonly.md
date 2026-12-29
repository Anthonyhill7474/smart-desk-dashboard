
# Google Calendar Read-Only OAuth Architecture Decision

## Status

Approved by the project owner for implementation upon
review and commit of this document.

Approval identifier: `calendar.oauth.readonly`

Related features:

- F046 — Mock Calendar provider.
- F047 — Calendar dashboard interface.
- F048 — Google OAuth authorization.
- F049 — Google Calendar adapter.
- F050 — Live Google Calendar acceptance.

This approval authorizes the implementation of Google
Calendar read-only OAuth and fixture-based verification.

It does not attest live account access, platform credential
storage verification or successful external service testing.

## 1. Objective

Integrate the owner's personal Google Calendar into the
Smart Desk Dashboard using authorized, read-only access.

The dashboard must display:

- Today's scheduled events.
- Upcoming events.
- All-day events.
- Recurring event occurrences.
- Event start and end times.
- Calendar availability and connection status.
- Last successful data refresh.
- Appropriate empty, loading, stale and unavailable states.

Calendar functionality must remain usable alongside the
existing Spotify, Productivity and Device Settings modules.

The integration must support local macOS development and
eventual deployment on Raspberry Pi OS ARM64.

## 2. Google Cloud Project

Use an owner-controlled Google Cloud project named:

Smart Desk Dashboard

Enable:

- Google Calendar API.
- Google Sheets API for future implementation.

Enabling Google Sheets API does not authorize Sheets access.

No Gmail, unrestricted Google Drive or other Google API
permissions are approved by this decision.

The Google Cloud project may be reused for future
integrations, subject to separate authorization decisions.

The dashboard is a personal application intended for the
project owner, not a publicly distributed multi-user service.

Any paid services, external publishing or expanded account
access require separate owner approval.

## 3. OAuth Client Registration

Use a Google OAuth 2.0 Web application client.

Client name:

Smart Desk Dashboard - Calendar

Use a dedicated Calendar OAuth client so future Google
Sheets authorization can remain logically separate.

The OAuth client is owned and configured by the project
owner through Google Cloud Console.

The OAuth consent audience is External, initially with
publishing status Testing.

Only the owner's explicitly selected Google account is
authorized as a test user.

No public application publishing is approved.

## 4. OAuth Flow

Use the OAuth 2.0 Authorization Code flow.

The ASP.NET Core backend is responsible for:

- Initiating authorization.
- Generating and validating authorization state.
- Receiving the authorization callback.
- Exchanging the authorization code.
- Managing access and refresh tokens.
- Refreshing authorization.
- Calling the Google Calendar API.
- Disconnecting the integration.

Use PKCE with S256 where supported by the selected Google
web-server OAuth implementation. Validate its compatibility
before claiming it is implemented.

Use a cryptographically secure, short-lived, single-use
authorization state bound to the initiating browser.

Reject invalid, expired, missing, replayed or mismatched
authorization state.

Request offline access using:

access_type=offline

If Google does not return a refresh token, provide an
explicit reauthorization path. Request consent again only
when necessary to recover persistent authorization.

Do not repeatedly prompt the owner for consent during
ordinary application startup.

Use Google's documented authorization and token endpoints.

Do not implement custom login credential collection.

## 5. Callback and Local Network Boundary

The approved local OAuth callback URI is:

http://127.0.0.1:5080/api/integrations/google/calendar/callback

The callback must be registered exactly in Google Cloud
Console.

Use the existing ASP.NET Core backend listening on:

http://127.0.0.1:5080

The React development frontend remains available at:

http://127.0.0.1:5173

The OAuth callback belongs to the backend, not React.

The integration must not expose OAuth endpoints to public
network interfaces.

Preserve the established Spotify authorization safeguards
where applicable:

- Loopback validation.
- Strict expected host validation.
- Same-origin validation for authorization mutations.
- Short-lived browser-bound authorization attempts.
- Appropriate cross-site request forgery protection.
- No-store responses for sensitive endpoints.
- No-referrer policy for OAuth callback responses.
- Same-origin referrer policy on local authorization forms
  where required for valid Origin headers.
- No credentials or authorization codes in logs.

Both macOS and Raspberry Pi authorization must occur
through a browser on the machine hosting the loopback
callback, unless a separately approved provisioning
mechanism is implemented.

Any callback, hostname, port or network-boundary change
requires owner review.

## 6. Approved OAuth Scopes

Request only the following Calendar scopes:

https://www.googleapis.com/auth/calendar.calendarlist.readonly

https://www.googleapis.com/auth/calendar.events.readonly

These scopes authorize calendar discovery and event reads.

The application must not request permissions to create,
edit, delete or share calendars or events.

The Calendar integration must not request Google Sheets,
Gmail or unrestricted Google Drive permissions.

Future Google integrations require their own reviewed
authorization decisions and explicit consent.

Separate provider configuration and stored token
namespaces must be maintained.

## 7. Owner Configuration

Use the existing owner configuration file:

~/.config/smart-desk-dashboard/config.json

The proposed non-secret Calendar configuration is:

{
  "calendar": {
    "client_id": "OWNER_CONFIGURED_CLIENT_ID",
    "redirect_uri": "http://127.0.0.1:5080/api/integrations/google/calendar/callback",
    "configured": false
  }
}

Preserve all existing provider configuration.

The configured flag is an owner readiness declaration.
It must remain false until actual provider configuration
has been prepared.

The Client ID and callback URI are non-secret identifiers.

Actual client secrets, access tokens, refresh tokens and
private calendar identifiers must remain outside Git.

The implementation must document the exact runtime
configuration keys and owner-operated startup procedure.

Extend the unified application launcher to support
explicit Calendar enablement without requiring the owner
to paste lengthy startup commands.

Mock providers must remain the default.

## 8. Credential Storage

Reuse the approved persistent OAuth infrastructure
developed for Spotify.

The backend must use dependency-injected credential
storage abstractions with synthetic alternatives for tests.

On macOS, use Apple Security framework generic-password
items under the approved application service namespace:

com.smart-desk-dashboard.oauth

Use separate account identifiers:

- google-calendar-client-secret
- google-calendar

The first item represents the static OAuth client secret.
The second represents persistent Calendar authorization.

Do not mix static client credentials with rotating OAuth
refresh tokens.

Bind stored authorization to the intended OAuth client
configuration and approved scopes.

Retain access tokens in backend process memory unless
persistent access-token storage is separately justified.

Store the minimum required refresh credentials in the
approved credential store.

Handle missing, invalid, revoked, inaccessible or corrupted
credentials safely.

Do not expose credentials through:

- Source control.
- Application logs.
- Terminal output.
- Command-line arguments.
- Frontend environment variables.
- React application state.
- SignalR payloads.
- Test fixtures.
- Autonomous coding prompts.

Respect normal Keychain access controls.

Do not create unrestricted Keychain access permissions.

Document actual credential-store access limitations.
Native execution under the same macOS owner account must
not be represented as strong credential isolation.

For Raspberry Pi OS, use the future approved protected,
application-writable Linux credential-store mechanism.

Linux persistent authorization must fail closed until
the mechanism is approved and available.

Do not silently fall back to plaintext refresh-token
storage.

Device-specific credential storage requires separate
platform verification.

## 9. Authorization Lifecycle

The integration must support:

- First-time account authorization.
- Persistent authorization across backend restarts.
- Automatic access-token refresh.
- Refresh-token rotation where applicable.
- Refresh responses without a replacement refresh token.
- Temporary connectivity failure.
- Rate limiting and retry backoff.
- Revoked or expired authorization.
- Explicit disconnect.
- Owner-initiated reauthorization.

Concurrent refresh operations must not overwrite newer
authorization state.

A temporary provider failure must not destroy valid stored
authorization.

Disconnect must remove locally stored Calendar
authorization, clear in-memory tokens and invalidate
pending authorization work.

The static client registration secret may remain
configured after disconnect.

Disconnect must not affect Spotify or future Google Sheets
authorization.

Local disconnect and external Google account revocation
must be clearly distinguished.

Google OAuth applications configured as External and
Testing may issue refresh tokens that expire after seven
days for these scopes.

The application must handle provider-imposed refresh-token
expiration and display a clear reauthorization-required
state.

Persistent storage does not guarantee indefinite
authorization.

## 10. Calendar Selection and Privacy

Allow the owner to select which readable calendars are
displayed by the dashboard.

Start with the primary calendar as the initial suggested
selection.

Additional calendars must be deliberately selected.

Only query selected calendars during normal operation.

Calendar selection is an application-level restriction.
The approved Google scopes may technically permit access
to other readable calendars.

Do not collect unrelated Google account data.

Do not persist complete private event history unless there
is a separately approved requirement.

Return only the event information needed by the dashboard.

Avoid exposing unnecessary event descriptions, attendee
details, private attachments, conference links or location
information.

Use synthetic calendar names, identifiers and events in
tests and documentation examples.

Never include real private calendar contents in diagnostic
logs or autonomous coding sessions.

## 11. Melbourne Timezone

Use Australia/Melbourne as the effective dashboard timezone.

Handle timezone conversion using timezone-aware date and
time representations.

Do not hardcode Australian Eastern Standard Time offsets.

Support daylight saving transitions.

Preserve the date semantics of all-day events.

Display timed events using Melbourne local time.

Support recurring event occurrences through the Google
Calendar API's appropriate event expansion behaviour.

Test:

- Ordinary timed events.
- Events crossing midnight.
- All-day events spanning multiple days.
- Recurring events.
- Daylight saving start and end transitions.
- Events originating in other timezones.
- Empty calendars.
- Cancelled events.

## 12. Google Calendar Adapter

Implement the real Google Calendar adapter behind the
existing mock Calendar provider boundary.

The adapter must communicate with Google through authorized
backend HTTP requests.

Prefer the smallest appropriate Google API client or
HTTP implementation consistent with the project.

Do not call Google Calendar directly from React.

Support calendar discovery and selected-calendar event
queries, including pagination where applicable.

Use bounded request timeouts, cancellation and appropriate
retry behaviour.

Avoid excessive polling.

Implement a configurable refresh interval with a proposed
default of five minutes.

Provide an explicit manual refresh action.

Respect Google API quotas and provider retry guidance.

Do not initiate paid API usage without owner approval.

Temporary API failures must not block other dashboard
modules.

## 13. Integration States

Calendar integration status must distinguish:

- Not configured.
- Disconnected.
- Authorizing.
- Loading.
- Connected and available.
- Stale data.
- Temporarily unavailable.
- Reauthorization required.
- Credential or configuration error.

Map these meanings to the existing integration status
contract where possible rather than creating incompatible
status systems.

Device Settings should provide the owner with:

- Calendar connection status.
- Last successful refresh.
- Relevant configuration or authorization error.
- Supported authorization and disconnect actions.

Do not expose credential material or raw provider
responses in integration status.

## 14. Automated Verification

All autonomous development and independent automated
verification must use synthetic configuration, fake OAuth
responses and synthetic calendars.

Add tests covering:

- Correct authorization URL construction.
- Exact callback selection.
- Approved scope enforcement.
- Offline authorization.
- Authorization state validation and expiry.
- PKCE where implemented.
- Browser-bound callback validation.
- Invalid and replayed callbacks.
- Actual browser form submission.
- Rejected cross-origin mutations.
- Successful token exchange.
- Persistent authorization restoration.
- Refresh-token handling.
- Disconnect and reconnect.
- Credential namespace separation.
- Calendar discovery.
- Selected-calendar filtering.
- Event pagination.
- All-day and recurring events.
- Melbourne daylight saving handling.
- Temporary service failures.
- Rate limiting.
- Invalid or revoked credentials.

Add frontend and browser tests for Calendar rendering and
integration states.

Verify compatibility with the existing dashboard, Spotify,
Productivity, navigation and hardware simulator.

Automated verification must not access the owner's real
Google account, credentials or private calendars.

## 15. Live Acceptance

F050 remains a separate owner-controlled live acceptance
feature.

Before live acceptance, the owner must:

1. Register the approved Google OAuth client.
2. Enable Google Calendar API.
3. Configure the consent screen and test user.
4. Prepare the approved private client credential storage.
5. Configure the runtime Client ID and callback URI.
6. Set the non-secret Calendar readiness flag.
7. Start the reviewed application.
8. Authorize the selected Google account.
9. Select the intended calendar.
10. Verify real events, all-day events, recurring events,
    refresh, authorization restoration and disconnect.

Record calendar.live and calendar.access approvals only
after their respective requirements have been satisfied.

Complete the independent verification required by the
harness before marking F050 complete.

Fixture-based verification does not constitute live
acceptance.

If live acceptance or platform verification is unavailable,
leave the corresponding feature outstanding.

## 16. Out of Scope

This decision does not authorize:

- Creating or modifying calendar events.
- Deleting calendar events.
- Gmail integration.
- Unrestricted Google Drive access.
- Google Sheets account access.
- Public application distribution.
- Paid services.
- Uploading private calendar information to AI services.
- Changes to operating system security settings.
- Unreviewed Linux credential storage.
- Physical Raspberry Pi deployment.

## 17. References

Google Cloud Console:
https://console.cloud.google.com/

Google Calendar API:
https://developers.google.com/workspace/calendar/api

Calendar authorization scopes:
https://developers.google.com/workspace/calendar/api/auth

OAuth consent configuration:
https://developers.google.com/workspace/guides/configure-oauth-consent

OAuth client registration:
https://developers.google.com/workspace/guides/create-credentials

Web-server OAuth:
https://developers.google.com/identity/protocols/oauth2/web-server

OAuth token expiration:
https://developers.google.com/identity/protocols/oauth2

Existing project credential-storage decision:
docs/decisions/spotify.token-storage.md

## 18. Owner Approval

The owner approves the implementation of the read-only
Google Calendar integration within the scope of this
decision.

Implementation must preserve the project's existing
security, credential handling, independent verification
and autonomous harness safeguards.

This document contains no actual account credentials.

Any significant deviation from this architecture requires
separate owner review.
