# Spotify authorization

F042 uses Authorization Code with PKCE for the owner-registered Smart Desk
Dashboard app. The exact registered callback is
`http://127.0.0.1:5080/api/integrations/spotify/callback`. The playback scopes
are `user-read-playback-state` and `user-modify-playback-state`.

Select `Integrations__Spotify__Provider=Spotify` and supply the registered
`Integrations__Spotify__RedirectUri` and the application's
`Integrations__Spotify__ClientId` in the backend environment. The equivalent
configuration keys use `Integrations:Spotify:` followed by `Provider`,
`RedirectUri` or `ClientId`. A missing client ID or a callback that differs
from the registered URI leaves the connection disconnected. Local mock
playback uses its own provider setting.

In a separately protected, owner-reviewed session, bind the backend to
`http://127.0.0.1:5080`. **Connect Spotify** on the disconnected playback
screen and **Connect Spotify** or **Disconnect Spotify** in Device Settings
open the backend confirmation page at
`http://127.0.0.1:5080/api/integrations/spotify`. The owner confirms the action
on that page. The links are available from the dashboard on the supported
loopback origins, including the local development dashboard on port 5173.
Other origins show setup guidance. On the Pi, the owner can forward MacBook
loopback port 5080 over SSH to the Pi's loopback port 5080 and open the
confirmation page from the MacBook.

**Authorize Spotify** starts Authorization Code with PKCE (S256) and requests
the two playback scopes above. The backend gives the browser a
short-lived HTTP-only cookie to bind the callback to the browser that started
the flow. After Spotify returns the authorization code, the backend validates
the single-use state and exchanges the code for tokens. The browser redirect
to Spotify includes OAuth's public client identifier and PKCE challenge.
The playback screen and Device Settings refresh local status while open.
The status response includes the connection state, authorization configuration
state, whether Spotify playback is selected, and whether the request reaches
the configured backend's loopback port.

Access tokens remain in backend memory. In launcher Spotify mode, the
refresh credential is stored as a versioned macOS Keychain generic-password
item using service `com.smart-desk-dashboard.oauth` and an account consisting
of `spotify:` and a SHA-256 fingerprint of the configured client ID. The
backend loads that item after restart and requests a fresh access token.
Rotated refresh credentials are saved; an omitted replacement retains the
existing credential. Temporary failures do not remove it. Store failures
report an error rather than silently claiming persistence.

**Disconnect Spotify** deletes the local credential, clears the in-memory
session and invalidates pending work. A removal failure is reported and must
be resolved before assuming a restart will stay disconnected. This is not
revocation at Spotify: use [Spotify account apps](https://www.spotify.com/account/apps/)
to revoke access separately. An invalid refresh grant removes the credential
and requires reauthorization.

The Keychain uses normal platform access controls and may prompt the owner.
The actual restrictions have not yet been verified; a shared `dotnet`
executable and same-user processes are not a proven per-application security
boundary. Linux persistent authorization fails closed pending its own approved
design. Tests use synthetic stores, not the owner's Keychain.
[Token storage decision](decisions/spotify.token-storage.md)

Keychain requests use native synchronous calls, which can wait for an owner
authorization prompt and cannot be forcibly canceled while the operating
system is handling that prompt. A denied or unavailable Keychain is reported
as an error. If a replacement credential cannot be saved, the backend retains
it in memory for a retry; a restart before that retry may require
reauthorization.

## Owner-only restart check

After reviewing the revision and the Keychain access policy, run
`.venv/bin/python scripts/run_dashboard.py --mode spotify`, authorize through
the loopback page, then stop with Ctrl+C. Start the same command again and
confirm playback and integration status recover without authorizing again.
Inspect the Keychain item's access controls without revealing its value; record
the observed restrictions and any shared-runtime limitations. Disconnect,
restart and confirm authorization stays disconnected. Do not copy tokens or
private account information into evidence. F079 remains incomplete until
separately accepted by the owner.

## Spotify playback reads

Set `Playback__Provider=Spotify` as well as the authorization configuration
above to show Spotify playback on Home and the Spotify page. The dashboard
defaults to `Playback__Provider=Mock` in both Development and Production.
Selecting Spotify without enabling or completing its authorization shows
Spotify as disconnected. To return to the synthetic fixtures, select `Mock`
and restart the backend.

With an authorized session, one backend worker reads
`GET https://api.spotify.com/v1/me/player`. It waits five seconds after
each refresh finishes before the next attempt. Token acquisition and the
player read share a four-second deadline and are canceled on shutdown.
HTTP 429 and 403 clear the snapshot and pause player requests for at least
five seconds, honoring `Retry-After` when supplied and using a one-minute
delay otherwise. Timeouts and other failed reads clear the snapshot until a
successful refresh. Other dashboard APIs read and update their own state
while a provider request is in flight.

Changed snapshots trigger the existing dashboard connection to refresh
the Spotify page and Home summary. `GET /api/playback` reads the shared
snapshot without contacting Spotify. It returns an idle snapshot when Spotify
reports no track. The volume can be unknown. The track title links to Spotify
where a valid track ID is available. Artwork uses only validated HTTPS
image URLs from Spotify's image CDN and is displayed uncropped. The
browser receives playback metadata and public image and track links.
Authorization material and provider response bodies stay in the backend.

## Spotify playback controls

The Spotify page and the simulated button and encoder mappings use the same
backend commands. With an active, controllable device, the page offers
previous, next, play and pause. Volume changes require a device that reports
volume control. Open the **Devices** tab to list Spotify Connect devices
and switch to a selectable device even when playback is idle. Restricted
devices and devices without an ID appear as unsupported.

| Dashboard request | Effect |
| --- | --- |
| `GET /api/playback/devices` | Fetch the available devices from Spotify. Each entry has `id`, `name`, `isActive` and `isSelectable`. |
| `PUT /api/playback/device` with `{"deviceId":"fixture-device"}` | Recheck the target against the current device list and transfer playback without forcing it to start. |

Volume and transport requests use the same routes as mock playback. Browser
commands must be same-origin. The backend serializes requests against Spotify
and gives each operation four seconds, including any token refresh, device
check and follow-up player read. Successful commands read the player again
and publish changed snapshots to the Spotify page and Home. The periodic poll
picks up changes that Spotify applies after that first read.

The backend sends each mutation once. A timeout can occur after Spotify accepts
a command. **Retry** reads the current snapshot. Rate-limit responses pause
upstream requests for the same backoff as the player poll.

| HTTP status | Playback problem |
| --- | --- |
| 503 | Disconnected or temporarily unavailable |
| 429 | Rate limited |
| 422 | Action or target device unsupported |
| 409 | No active device or the selected device is no longer available |
| 504 | Request timed out |
