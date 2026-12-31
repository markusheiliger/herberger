# Contract: Management API (`/api/management/v1`)

**Consumer**: the Management Web UI, which the Platform serves itself. **Owner**: the
Platform. This interface is not consumed by another component, so its OpenAPI document is
committed in the Platform as
`src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, not in
`src/shared/platform-api` (research R4). The same drift and response-shape checks as the Client and
Staff APIs keep it in step with the code. All [HTTP conventions](http-conventions.md) apply.

Every endpoint except sign-in, invitation activation and account recovery requires the cookie
of an active member with administrator access. A signed-in member without administrator access
gets `403 forbidden` with a problem `detail` naming an administrator to contact (User Story 2,
scenario 4).

## Account flows (no session required)

| Method and path | Purpose |
|---|---|
| `POST /auth/sign-in` | Sign in with email and password; sets the cookie |
| `POST /auth/sign-out` | Sign out. Clears the cookie with or without a valid session and needs no antiforgery header, so members without administrator access and stale sessions can always sign out (research R17). Always `204`. |
| `POST /auth/invitations/{token}/activate` | Set a password and activate an invited account (for coaches and administrators) |
| `POST /auth/recovery` | Request an account-recovery email. Always returns `202`, whether or not the address exists. |
| `POST /auth/recovery/{token}` | Set a new password with a recovery token |

## Administration

| Area | Endpoints | Rules |
|---|---|---|
| Members | `GET /members`; `GET /members/{id}`; `POST /members/invitations` `{ email, displayName, isAdministrator }`; `PATCH /members/{id}` (administrator access); `POST /members/{id}/revoke`; `POST /members/{id}/reinvite` | `GET /members?eligibleForCoaching=true` omits revoked members. Invitations are queued as email (FR-008). Changing administrator access or revoking rotates the member's security stamp. `409 last-administrator` protects the last administrator (FR-012). |
| Teams | `GET /teams`; `GET /teams/{id}`; `POST /teams`; `PATCH /teams/{id}` (rename); `POST /teams/{id}/archive`; `GET /teams/{id}/coaches`; `PUT /teams/{id}/coaches` `{ memberIds }` | Assignments are paged separately from teams and omit revoked members. Any member who isn't revoked can be assigned, administrators included. Changes are visible to coaches on their next request. Replacement is atomic and accepts up to 500 ID entries (including duplicates) and 32 KiB (32768 bytes) of JSON. Exceeding the item limit returns `400`; exceeding the byte limit returns `413`. Neither changes the roster or its version. |
| Staff Managers | `GET /staff-managers`; `POST /staff-managers` `{ displayName, contactEmail, registrationId? }` → `201` with `{ id, secret: "hm_…" }` (the secret is shown once); `POST /staff-managers/{id}/revoke`; `GET /staff-managers/{id}`; `GET /staff-managers/{id}/attempts`; `GET /job-attempts/{attemptId}/log`; `GET /job-attempts/{attemptId}/history` | Revoking removes access immediately and queues the revocation email to `contactEmail` (FR-038a). Read `settlementStatus` (`pending`, `retrying`, or `completed`) independently of email delivery to follow the background closing of open attempts. Attempt items are `{ attemptId, jobId, kind, attemptNumber, result, failureReason?, traceId, hasLog }`. The log read streams the attempt's job log as `text/plain` and returns `404` when it has none. The history read returns `{ traceId, progress: { count, firstAt?, lastAt?, lastPercent? }, events: [{ kind, occurredAt, detail }], rejections: [{ errorType, count, firstAt, lastAt }] }`; events are paged in order with at most 100 per page, progress reports are one grouped entry, and rejections are grouped by error type (FR-033, Principle XI, research R19). |
| Analyses | `GET /analyses?stage=` ; `GET /analyses/{id}` | Club-wide workflow status: stage, timing, failure reason and each artifact's kind and size (FR-011, FR-033). No artifact content; reviewing results stays in the Client (FR-013, research R17). |
| Media | `GET /videos?matchId=`; `GET /videos?videoId={id}`; `DELETE /videos/{id}`; `DELETE /artifacts/{id}`; `GET /media-deletions/{id}` | Deleting requires `If-Match` and hides the content immediately. It returns `202` with a `Location` for tracking removal of the stored objects. The UI asks for confirmation first and reports cleanup separately (FR-026). |
| Email | `GET /email-deliveries?status=failed`; `GET /email-deliveries?deliveryId={id}`; `POST /email-deliveries/{id}/retry?operationId={operationId}`; `GET /email-deliveries/{id}/retries/{operationId}` | Delivery failures are shown here only (FR-038a). The optional operation ID tracks a specific retry. |
| Audit | `GET /access-denials` | FR-005 |
| Settings | `GET /me`; `PATCH /me/notification-settings` | FR-038b. The last write wins; no `If-Match` (research R17). |

The UI supplies a fresh `creationId` UUID when inviting a member or creating a team. The
Platform uses it as the record ID and rejects a duplicate ID without changing the existing
record. A creation response's `Location` points to the administrator-only by-ID read, which
returns the current version and `ETag` even for revoked members and archived teams. The UI uses
that read to reconcile changes, checking the exact ID rather than scanning the list or matching
an email or team name. An unavailable check only allows checking again. A `404` during creation
recovery allows an explicit retry using the original ID and values; a conflict on
that retry prompts another check of the same ID. No submission is replayed automatically.

Media deletion status includes the operation ID, `totalObjects`, `remainingObjects`, and
`discovering`. While `discovering` is true, the counts cover only files found so far, and
`remainingObjects` can reach zero before more files are found. Status is `pending` while cleanup
runs, `retrying` after a storage error, and `completed` only once discovery has ended and all
files are removed. The Platform retries automatically. If retrying persists, the UI directs
the administrator to the Platform operator; retrying does not restore coach access.

The UI supplies a fresh UUID as `registrationId` for each Staff Manager submission. If the
response is lost, it checks `GET /staff-managers/{id}` with that exact ID and a five-second
deadline. As with invitations and teams, a `404` allows an explicit retry with the original
ID and values, but an unavailable check does not. A duplicate ID returns `409` without disclosing or changing
the secret. A status response never includes the secret; revoke a confirmed active
registration whose secret was lost and register a replacement.

`POST /email-deliveries/{id}/retry` queues a failed delivery and returns an empty `202`.
When the caller supplies an `operationId` UUID in the query, `Location` is
`/api/management/v1/email-deliveries/{id}/retries/{operationId}`. Resubmitting the same
delivery and operation IDs returns the same receipt without queuing again. An unknown
delivery returns `404`; a delivery that is not failed returns `409` unless that receipt
already exists. Without an operation ID, `202` has no `Location`; use
`GET /email-deliveries?deliveryId={id}` to check the current delivery status.

The receipt read returns `200` with `{ status }` (`queued`, `sent`, or `failed`; a delivery being
sent reports `queued`) or `404`
if that delivery and operation pair has no receipt. An earlier failed retry stays `failed`
when a later retry queues the same delivery again. Background operations checks the exact
receipt to reconcile an unconfirmed submission; a missing receipt is not a failed send,
and an unavailable check does not establish that the retry was never queued.

## UI behavior requirements

These are verified by the end-to-end tests listed in [quickstart](../quickstart.md).

- **Scope**: there are no screens for match preparation, video review or presentation
  (FR-013).
- **Responsiveness**: every action shows pending feedback within 100 ms and a final success or
  failure. 95% of actions finish within 1 s (FR-016, SC-006).
- **Accessibility**: WCAG 2.2 Level AA, every task can be completed with the keyboard, and
  automated axe checks of every page report no violations (FR-015, SC-007). The keyboard-only
  walkthrough runs in the default suite; the assistive-technology review, a release acceptance
  check, does not replace it. Research R18 lists
  the rules every screen follows.
- **Wording and conventions**: domain terms match `docs/ux-conventions.md` and the Client
  (Principle VIII).
