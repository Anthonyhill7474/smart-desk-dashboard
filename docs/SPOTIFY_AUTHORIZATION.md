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
