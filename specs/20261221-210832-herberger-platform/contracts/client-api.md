# Contract: Client API (`/api/client/v1`)

**Consumer**: the desktop Client. **Owner**: the Platform. **Published as**:
`src/shared/platform-api/client.v1.openapi.yaml` (research R4). All
[HTTP conventions](http-conventions.md) apply. Every endpoint except the sign-in endpoints
requires a member's bearer token. Any active member may use it, administrators included; every
member reaches only the teams they are assigned to (FR-004). Administration stays in the
Management Web UI (FR-013).

## Session

| Method and path | Purpose | Notes |
|---|---|---|
| `POST /auth/token` | Sign in with email and password | Returns `{ accessToken, expiresIn, refreshToken }`. Lockout follows Identity defaults. |
| `POST /auth/refresh` | Exchange a refresh token | The refresh token rotates on each use. A revoked member gets `401`. |
| `POST /auth/logout` | Revoke the current refresh token | `{ refreshToken }`; no bearer token needed, so a device can sign out after its access token expired. Always `204`, whether or not the token was valid (research R17). |
| `GET /me` | The signed-in member | `{ id, displayName, email, isAdministrator, notificationEmailsEnabled }` |
| `PATCH /me/notification-settings` | `{ notificationEmailsEnabled: bool }` | FR-038b. The member's own setting; the last write wins and no `If-Match` is needed (research R17). |

## Teams and matches

| Method and path | Purpose | Rules |
|---|---|---|
| `GET /teams` | The teams assigned to the coach | Only teams that aren't archived (FR-004) |
| `GET /teams/{teamId}/matches` | The team's matches, paginated | `404` when the coach isn't assigned to the team |
| `POST /teams/{teamId}/matches` | Create a match | `{ title, kickoffAt?, notes? }` → `201` with an `ETag` |
| `GET /matches/{matchId}` | Match details | |
| `PATCH /matches/{matchId}` | Update a match | Requires `If-Match` |
| `POST /matches/{matchId}/archive` | Archive a match | Requires `If-Match`. Withdraws any running analyses and hides the match's media (FR-026). Archiving an archived match returns `204` without a version check. |

## Videos

| Method and path | Purpose | Rules |
|---|---|---|
| `POST /matches/{matchId}/videos/uploads` | Start a video upload session | Conventions § Upload sessions. `413` above the configured limits. |
| `PUT /matches/{matchId}/videos/uploads/{uploadId}/parts/{partNumber}` | Send one part | |
| `GET /matches/{matchId}/videos/uploads/{uploadId}` | Show upload progress | For resuming |
| `POST /matches/{matchId}/videos/uploads/{uploadId}/complete` | Finish the upload and submit the video for inspection | `202` with `{ videoId, inspectionState: "pending" }`. Repeating completion returns the same video ID and receipt. The video can be tracked immediately; playback requires acceptance. |
| `DELETE /matches/{matchId}/videos/uploads/{uploadId}` | Cancel the upload | |
| `GET /matches/{matchId}/videos` | The match's videos, paginated | |
| `GET /videos/{videoId}` | One video | `{ id, inspectionState, rejectionReason?, durationMs?, width?, height?, … }` |
| `GET /videos/{videoId}/playback` | Stream the playback rendition | Range requests supported (FR-023). `409` until the video is `accepted`. |
| `HEAD /videos/{videoId}/playback` | Get the playback rendition's headers without streaming it | Same access and acceptance rules as GET (`401`, `403`, `404`, `409`). See [Media reads](http-conventions.md#media-reads) for bodyless responses, range and conditional requests, and response headers. |

## Analyses

| Method and path | Purpose | Rules |
|---|---|---|
| `POST /videos/{videoId}/analyses` | Request an analysis | `202` with `{ analysisId, stage: "waiting" }`. `409` if the video isn't `accepted` (FR-025). |
| `GET /matches/{matchId}/analyses` | The match's analyses, paginated | |
| `GET /analyses/{analysisId}` | Analysis status | `{ id, stage, stageChangedAt, failureReason?, artifacts: [{ id, kind, sizeBytes }] }` (FR-033). A job attempt that fails and is retried returns the analysis to `waiting` and is not a failure; `failureReason` is set only when the analysis finally failed (research R17). |
| `GET /artifacts/{artifactId}` | Stream an artifact | Range requests supported. Detection results are served as `application/json`; the overlay video as `video/mp4`. |
| `HEAD /artifacts/{artifactId}` | Get the artifact's headers without streaming it | Same access rules as GET (`401`, `403`, `404`) and the same media type. See [Media reads](http-conventions.md#media-reads) for bodyless responses, range and conditional requests, and response headers. |

## Contract tests (FR-041)

- **Drift**: the OpenAPI document the Platform generates matches the committed
  `client.v1.openapi.yaml`.
- **Response shapes**: every success and problem response in the integration suite validates
  against the document's schemas.
- **Access**: an administrator who isn't assigned to the team, a coach of another team, and a
  revoked coach each
  receive the documented denial on every endpoint (FR-042).
