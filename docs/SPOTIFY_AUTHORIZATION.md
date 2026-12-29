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
`http://127.0.0.1:5080` and open
`http://127.0.0.1:5080/api/integrations/spotify` directly in a browser.
**Authorize Spotify** starts Authorization Code with PKCE (S256) and requests
the two playback scopes above. The backend gives the browser a
short-lived HTTP-only cookie to bind the callback to the browser that started
the flow. After Spotify returns the authorization code, the backend validates
the single-use state and exchanges the code for tokens. The browser redirect
to Spotify includes OAuth's public client identifier and PKCE challenge.
Device Settings receives only the connection state.

Both tokens stay in backend process memory. The backend refreshes an expired
access token when a backend consumer next requests it. **Disconnect Spotify**
clears the local session and any pending attempt. To revoke the app's access
with Spotify, remove it from the account's connected apps page. After
revocation, disconnect, or backend restart, reauthorize from the same
loopback page. Device Settings reports Disconnected once Spotify rejects an
expired or revoked refresh grant. [Spotify account apps](https://www.spotify.com/account/apps/)

Persistent refresh-token storage requires separate owner review of the
platform mechanism. The approved design calls for evaluating macOS Keychain
and an app-specific protected, writable store on Raspberry Pi OS. F042 uses
synthetic fixtures, and platform credential-store protections and live
behavior remain owner verification. [Token storage decision](decisions/spotify.token-storage.md)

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
volume control. Open **Playback devices** to list Spotify Connect devices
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
