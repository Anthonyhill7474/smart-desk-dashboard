# Spotify Token Storage — Architecture Decision

## Decision

Use backend-managed Spotify authorization through Authorization Code with PKCE.

## Development environment

- Autonomous development and automated verification use synthetic credentials and mocked Spotify responses.
- Live authorization is performed separately through the owner-reviewed application.
- The owner approved Apple Security framework generic-password items for
  macOS, using service `com.smart-desk-dashboard.oauth` and separate
  provider-specific account identifiers bound to the OAuth client
  configuration.
- Use normal Keychain access controls, without granting unrestricted access.
  Tokens must not appear in command arguments, logs, frontend state or Git.
- Verify actual Keychain access restrictions separately before claiming live
  platform acceptance. Native execution shares the owner account and may
  share a runtime executable with other applications; do not claim
  per-application isolation without evidence.

## Raspberry Pi production environment

- Use an application-specific protected credential store compatible with Raspberry Pi OS.
- Support persistent refresh tokens without requiring elevated privileges.
- Verify the selected storage mechanism before production deployment.
- Do not store plaintext tokens in source-controlled configuration.
- Fail closed for persistent authorization on Linux until its credential
  storage mechanism receives separate owner approval. Mock development
  remains available.

## Token lifecycle

- Keep access tokens in backend memory where practical.
- Persist refresh tokens only using the approved protected storage implementation.
- Refresh expired access tokens automatically.
- Handle expired or revoked refresh tokens by reporting that reauthorization is required.
- Clear locally stored authorization data when the owner disconnects Spotify.

## Security constraints

- Never expose raw tokens to the frontend.
- Never include credentials or tokens in Git, logs, agent prompts or test fixtures.
- Never give unattended native coding sessions access to live credentials.
- Treat native same-user execution as a development convenience, not a secure isolation boundary.
- Require owner-reviewed execution for live authorization and playback verification.

## Verification

Use synthetic authorization responses to verify token refresh, expiration, error handling, disconnection and reauthorization.

Actual credential-store protection and live Spotify behavior require separate owner verification.

## Scope

This decision authorizes the software design and fixture-based implementation only. It does not authorize live account access or attest that platform credential isolation has already been verified.