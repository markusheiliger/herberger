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
| `POST /auth/sign-out` | Sign out |
| `POST /auth/invitations/{token}/activate` | Set a password and activate an invited account (for coaches and administrators) |
| `POST /auth/recovery` | Request an account-recovery email. Always returns `202`, whether or not the address exists. |
| `POST /auth/recovery/{token}` | Set a new password with a recovery token |

## Administration

| Area | Endpoints | Rules |
|---|---|---|
| Members | `GET /members`; `GET /members/{id}`; `POST /members/invitations` `{ email, displayName, isAdministrator }`; `PATCH /members/{id}` (administrator access); `POST /members/{id}/revoke`; `POST /members/{id}/reinvite` | Read the current member and ETag before reviewing a stale change. Invitations are queued as email (FR-008). Changing administrator access or revoking rotates the member's security stamp. `409 last-administrator` protects the last administrator (FR-012). |
| Teams | `GET /teams`; `POST /teams`; `GET /teams/{id}`; `PATCH /teams/{id}` (rename); `POST /teams/{id}/archive`; `GET /teams/{id}/coaches`; `PUT /teams/{id}/coaches` `{ memberIds }` | Team responses are summaries. Read the current summary and ETag before reloading a roster for conflict review. Read the roster (including for archived teams) in pages of 50 by default, at most 100, ordered by assignment time and member ID. `PUT` replaces the full roster and uses the team's `If-Match` version. Any member who isn't revoked can be assigned, administrators included. Changes are visible to coaches on their next request. |
| Staff Managers | `GET /staff-managers`; `POST /staff-managers` `{ displayName, contactEmail }` → `201` with `{ id, secret: "hm_…" }` (the secret is shown once); `POST /staff-managers/{id}/revoke`; `GET /staff-managers/{id}/attempts` | Revoking ends every open attempt and queues the revocation email to `contactEmail` (FR-038a). |
| Analyses | `GET /analyses?stage=` ; `GET /analyses/{id}` | Club-wide workflow status (FR-011, FR-033) |
| Media | `GET /videos?matchId=`; `DELETE /videos/{id}`; `DELETE /artifacts/{id}` | Deleting requires `If-Match`, removes access immediately, and queues removal of the stored objects (FR-026). The UI asks for confirmation first. |
| Email | `GET /email-deliveries?status=failed`; `POST /email-deliveries/{id}/retry` | Delivery failures are shown here only (FR-038a). |
| Audit | `GET /access-denials` | FR-005 |
| Settings | `GET /me`; `PATCH /me/notification-settings` | FR-038b |

## UI behavior requirements

These are verified by the end-to-end tests listed in [quickstart](../quickstart.md).

- **Scope**: there are no screens for match preparation, video review or presentation
  (FR-013).
- **Responsiveness**: every action shows pending feedback within 100 ms and a final success or
  failure. 95% of actions finish within 1 s (FR-016, SC-006).
- **Accessibility**: WCAG 2.2 Level AA, every task can be completed with the keyboard, and
  automated axe checks report no violations (FR-015, SC-007).
- **Wording and conventions**: domain terms match `docs/ux-conventions.md` and the Client
  (Principle VIII).
