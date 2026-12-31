# Data Model: Herberger Platform

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Research**: [research.md](research.md)

All tables live in PostgreSQL, in the `app` schema, and are created by FluentMigrator
migrations. Workflow Core keeps its own tables in its `wfc` schema (research R7). Media
bytes live in the object store, never in the database. A stamp serves exactly one club
(FR-034), so tables carry no club key.

**Conventions**:
- **Identifiers**: Platform-generated entity IDs use UUIDv7 (`Ids.New`). Management accepts
  caller-selected UUIDs unchanged for member invitations, team creation and Staff Manager
  registration; these UUIDs need not be v7. See the
  [Management creation recovery rules](contracts/management-api.md#administration).
  Storage keys are defined by the migrations and need not be single UUIDs: for example,
  Team Assignment and Upload Part use composite keys and Data Protection Key uses an
  integer identity.
- **Timestamps**: `timestamptz` columns written from the Platform's `TimeProvider`.
- **Optimistic concurrency**: `version` integers on records that the Web UI or the Client
  edits.
- **Lists**: keyset pagination on `(created_at, id)` unless stated otherwise (research R12).

## Club

The single organization a stamp serves.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | Exactly one row, created by initialization |
| `name` | text | Required, 1–120 characters |
| `created_at` | timestamptz | |

## Member

A person with an account in the club.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | Uses the invitation's `creationId` unchanged if supplied; otherwise Platform-generated UUIDv7, including at bootstrap |
| `email` | citext | Required, unique, valid address |
| `display_name` | text | Required, 1–120 characters |
| `is_administrator` | boolean | Required, default `false`; grants the Management Web UI and nothing extra in the Client (FR-004) |
| `status` | enum `invited` \| `active` \| `revoked` | See state transitions below |
| `password_hash` | text | Null until activated |
| `security_stamp` | text | Rotated on revocation, administrator-access change or password change |
| `notification_emails_enabled` | boolean | Default `true` (FR-038b) |
| `access_failed_count` | integer | Default 0; failed sign-ins counted for Identity lockout |
| `lockout_end` | timestamptz | Null when the member is not locked out |
| `invited_by`, `invited_at`, `activated_at`, `revoked_at` | | Audit fields |
| `version` | integer | Optimistic concurrency |

**Rules**:
- Initialization provisions the first administrator as an `invited` member and queues an
  activation email. An existing invited or active administrator satisfies the bootstrap check.
- After activation, a demotion or revocation cannot remove the last active administrator
  (FR-012). `AdministratorWrite` takes a transaction-scoped advisory lock before rechecking the
  caller; `MembersEndpoints` counts only members with `is_administrator = true` and
  `status = active` in that same transaction before applying the change.
- A revoked member's next request is rejected. Each request compares `status` and
  `security_stamp` (research R2).

**State transitions**: `invited → active` (activates the invitation); `invited → revoked`
(withdraws the invitation); `active → revoked`; `revoked → invited` (re-invited by an
administrator).

## Member Token

Single-use invitation and account-recovery tokens.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `member_id` | uuid → Member | |
| `purpose` | enum `invitation` \| `recovery` | |
| `token_hash` | bytea | SHA-256 hash; the token itself is only emailed |
| `expires_at` | timestamptz | 7 days for invitations, 1 hour for recovery |
| `used_at` | timestamptz | Set once; the token cannot be used again |

## Member Refresh Token

Refresh tokens for the desktop Client's sign-in, which rotate on every use (research R2).

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `member_id` | uuid → Member | |
| `token_hash` | bytea | SHA-256 hash; the token itself is only returned to the Client |
| `expires_at` | timestamptz | 14 days after issue |
| `revoked_at` | timestamptz | Set on sign-out, on rotation, or when the member is revoked |
| `replaced_by` | uuid → Member Refresh Token | The token issued when this one was rotated |

**Rules**: A token can be exchanged only once, before `expires_at` and while `revoked_at` is null.
Using an already-rotated token revokes every refresh token of that member.

## Team

A group within the club that coaches are assigned to.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | Uses the `creationId` unchanged if supplied; otherwise Platform-generated UUIDv7 |
| `name` | text | Required, 1–120 characters, unique among non-archived teams |
| `archived_at` | timestamptz | Null while active; archiving hides the team from coaches (FR-026) |
| `version` | integer | |

## Team Assignment

Links a member to a team they coach; any member who isn't revoked can be assigned, including
administrators. The composite primary key is `(team_id, member_id)`; there is no separate ID.

| Field | Type | Rules |
|---|---|---|
| `team_id` | uuid → Team | Primary key with `member_id` |
| `member_id` | uuid → Member | The member must not be revoked |
| `assigned_at` | timestamptz | |

## Match

A fixture belonging to a team.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `team_id` | uuid → Team | Required; the coach must be assigned to it |
| `title` | text | Required, 1–200 characters (for example, the opponent) |
| `kickoff_at` | timestamptz | Optional |
| `notes` | text | Optional, at most 10,000 characters; stored as plain text, never rendered as HTML |
| `archived_at` | timestamptz | Hidden from coaches when set |
| `version` | integer | |

## Upload Session

A resumable upload of a video, a job artifact or a job log (research R5, R19).

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `purpose` | enum `video` \| `artifact` \| `job-log` | |
| `owner_member_id` / `owner_job_attempt_id` | uuid | Exactly one is set |
| `target_key` | text | The object-store key; never returned to callers |
| `s3_upload_id` | text | Internal |
| `declared_size` | bigint | At most the configured limit (20 GiB by default) |
| `parts` | one `upload_part` row per part | Composite primary key `(upload_session_id, part_number)`; part number (1–10,000), ETag and size |
| `status` | enum `open` \| `completed` \| `aborted` | |
| `last_activity_at` | timestamptz | Sessions inactive for 24 hours are aborted |

## Video

Uploaded match footage.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `match_id` | uuid → Match | |
| `uploaded_by` | uuid → Member | |
| `original_file_name` | text | Display only |
| `source_key` | text | Object-store key of the original file |
| `playback_key` | text | Key of the prepared fast-start MP4; set when accepted |
| `inspection_state` | enum `pending` \| `accepted` \| `rejected` | |
| `rejection_reason` | text | Required when rejected; user-safe text with a next step (FR-025) |
| `container`, `video_codec`, `audio_codec`, `duration_ms`, `width`, `height`, `frame_rate` | | Recorded by inspection (FR-024) |
| `size_bytes` | bigint | |
| `deleted_at` | timestamptz | Set when an administrator deletes the video; the stored objects are removed (FR-026) |

**State transitions**: `pending → accepted`; `pending → rejected`. Only an `accepted` video
can be analysed (FR-025).

## Media Deletion

The background removal of stored objects after an administrator deletes a video (including its
analyses' artifacts) or a single artifact (FR-026). The content is hidden as soon as the
deletion is accepted; this record tracks the cleanup that follows (see
[Management API: Media](contracts/management-api.md)).

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | The operation ID returned in the deletion's `Location` |
| `video_id` | uuid → Video | Set when a video is deleted |
| `artifact_id` | uuid → Artifact | Set when a single artifact is deleted; exactly one of `video_id` and `artifact_id` is set |
| `requested_by` | uuid → Member | The administrator who deleted the content |
| `requested_at` | timestamptz | |
| `status` | enum `pending` \| `retrying` \| `completed` | See state transitions below |
| `discovering` | boolean | `true` until every stored object of the deleted content has been found |
| `total_objects` | integer | Objects found so far; at least 0 |
| `remaining_objects` | integer | 0 to `total_objects`; can reach 0 while `discovering` is still `true` |
| `objects` | one `media_deletion_object` row per stored object | Primary key `(media_deletion_id, object_key)`; `removed_at` is set once removal is confirmed |
| `completed_at` | timestamptz | Set with `completed` |

**State transitions**: `pending → retrying` (a storage error; the Platform retries
automatically); `retrying → pending` (the next removal succeeds); `pending → completed` (only
when `discovering` is `false` and `remaining_objects` is 0). Object keys are never returned to
callers.

## Analysis

The durable record of one analysis request for one video.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `video_id` | uuid → Video | The video must be `accepted` |
| `requested_by` | uuid → Member | The coach who receives the outcome email (FR-038a) |
| `workflow_instance_id` | text | The Workflow Core instance |
| `stage` | enum `waiting` \| `detecting` \| `rendering` \| `completed` \| `failed` \| `withdrawn` | |
| `stage_changed_at` | timestamptz | Shown to coaches (FR-033) |
| `failure_reason` | text | User-safe and Platform-authored from the known cause of the final failure (research R17); never caller-supplied text. Set only when the analysis failed |

**State transitions**:
- `waiting → detecting` (a detection attempt was claimed) → `waiting` (the attempt failed and
  is retried) → … → `rendering` → `completed`
- Any non-final stage → `failed` (a job ran out of attempts) or `withdrawn` (the video was
  deleted or its match or team archived)
- `completed`, `failed` and `withdrawn` are final.

## Job

One unit of work within an analysis.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `analysis_id` | uuid → Analysis | |
| `kind` | enum `detection` \| `render` | |
| `required_cpu_cores` | numeric | Declared resource needs (FR-028a) |
| `required_memory_mib` | integer | |
| `requires_gpu` | boolean | No GPU setup is qualified as supported |
| `state` | enum `available` \| `claimed` \| `succeeded` \| `failed` \| `withdrawn` | |
| `attempt_count` | integer | 0–3 |
| `max_attempts` | integer | Fixed at 3 (FR-030) |
| `failure_reason` | text | |
| `version` | integer | Guards claims (SC-010) |

**State transitions**:
- `available → claimed`: a guarded update `WHERE state = 'available'`; exactly one claimant
  wins.
- `claimed → succeeded`: the outcome was reported as success.
- `claimed → available`: the attempt failed or its claim expired, and fewer than 3 attempts
  have been made.
- `claimed → failed`: the attempt failed or expired on the third attempt. This is a final
  failure: the terminal transaction captures the eligible opted-in administrators at
  failure time for later delivery through the email outbox (FR-038a, FR-038b).
- `available` or `claimed → withdrawn`: the analysis was withdrawn.

## Job Attempt

One claim of a job by a Staff Manager.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `job_id` | uuid → Job | |
| `attempt_number` | integer | 1–3 |
| `manager_id` | uuid → Staff Manager Registration | |
| `credential_hash` | bytea | The job credential's hash (research R3) |
| `claimed_at` | timestamptz | |
| `trace_id` | text | W3C trace ID (32 lowercase hex characters) generated when the attempt is claimed; every Platform log entry for the attempt carries it (Principle XI, research R19) |
| `first_progress_at` | timestamptz | Time of the first progress report; null before it (FR-033) |
| `last_progress_at` | timestamptz | Each progress report renews the claim |
| `progress_report_count` | integer | ≥ 0; incremented by each progress report. With `first_progress_at`, `last_progress_at` and `progress_percent` it is the attempt history's grouped progress entry (FR-033) |
| `progress_percent` | smallint | 0–100, optional; the last reported percentage |
| `ended_at` | timestamptz | Once set, ordinary job access ends; only stored-outcome replay may remain |
| `result` | enum `succeeded` \| `failed` \| `expired` \| `withdrawn` | Null while running |
| `outcome_payload` | jsonb | The first reported outcome; a duplicate report returns it (FR-031) |
| `log_object_key` | text | Private; set when the attempt's `job-log` upload completes; at most one per attempt (research R19) |
| `log_size_bytes` | bigint | Size of the job log, at most 10 MiB |

**Rules**: A claim expires when `last_progress_at` (or `claimed_at` before the first report)
is 5 minutes old (FR-030). Ordinary access requires an open, unexpired attempt and is scoped
to that attempt's job (FR-029). After the attempt ends, only the mapped `POST /api/staff/v1/job/outcome`
can accept the credential to replay an existing `outcome_payload`. Replay returns the stored
outcome unchanged and does not advance the workflow (FR-031). Replay also works after the
analysis was withdrawn (User Story 5, scenario 6). See the
[Staff credential lifetime contract](contracts/staff-api.md#credential-lifetime). A job log is
removed with the analysis's other stored objects when its video is deleted (FR-026).

## Job Attempt Event

One entry in an attempt's history (FR-033, research R19). Only administrators read it.

| Field | Type | Rules |
|---|---|---|
| `id` | bigint | Ordered per attempt |
| `attempt_id` | uuid → Job Attempt | |
| `kind` | enum `claimed` \| `upload-started` \| `upload-completed` \| `expired` \| `outcome` | Progress reports are not events; they are grouped on the Job Attempt (FR-033) |
| `occurred_at` | timestamptz | |
| `detail` | jsonb | Fixed fields per kind (upload purpose and size, outcome result and failure reason); never free text from Staff (research R17) |

**Rules**: Written in the same transaction as the change it records, so the history never
disagrees with the attempt. Removed with the attempt's job log when the video is deleted
(FR-026).

## Job Attempt Rejection

Requests the Platform rejected for one attempt, grouped by error type so a retrying job or
Manager cannot grow the history without bound (FR-033).

| Field | Type | Rules |
|---|---|---|
| `attempt_id` | uuid → Job Attempt | Part of the key |
| `error_type` | text | The problem document's `type` (research R13); part of the key |
| `count` | integer | Incremented on each rejection |
| `first_at` | timestamptz | |
| `last_at` | timestamptz | |

**Rules**: At most one row per attempt and error type, updated with a single upsert per
rejection. A request is attributed to an attempt only when its job credential identifies
one, or when it comes from the authenticated Manager whose `manager_id` holds the attempt it
names (for example a rejected claim release). Rejections without an attempt, including a
Manager naming an attempt it does not hold, are covered by the access-denial audit (FR-005). Removed
with the video (FR-026).

## Artifact

A stored processing result.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `analysis_id` | uuid → Analysis | |
| `job_attempt_id` | uuid → Job Attempt | Must belong to the analysis (edge case) |
| `kind` | enum `detection-results` \| `overlay-video` | |
| `object_key` | text | Private |
| `content_type` | text | |
| `size_bytes` | bigint | |
| `deleted_at` | timestamptz | |

**Uniqueness**: At most one artifact per `(analysis_id, kind)`. A duplicate outcome report
reuses the existing artifact (FR-031).

## Staff Manager Registration

A trusted contributor's Manager.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | Uses the `registrationId` unchanged if supplied; otherwise Platform-generated UUIDv7 |
| `display_name` | text | Required |
| `contact_email` | citext | Required; receives the revocation email (FR-010, FR-038a) |
| `secret_hash` | bytea | The secret is shown only once (research R3) |
| `status` | enum `active` \| `revoked` | |
| `registered_by`, `registered_at`, `revoked_by`, `revoked_at` | | Audit fields |
| `last_seen_at` | timestamptz | |
| `settlement_status` | enum `pending` \| `retrying` \| `completed` | Null while active; set to `pending` on revocation |

Revoking a registration removes its access and invalidates its job credentials at once. Its
open attempts then end in the background, each counted as a failed attempt; `settlement_status`
moves `pending → retrying` on a storage or database error, back to `pending` when the next try
succeeds, and to `completed` once no open attempt remains. It is reported as `settlementStatus`,
independently of the revocation email (see [Management API](contracts/management-api.md)).

## Email Delivery

The email outbox (research R11). Most notification triggers insert delivery rows directly
in their event transaction. For final job failure, later transactions insert one row per
captured recipient in bounded pages, checkpointing each page atomically with its inserts.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `template` | enum `invitation` \| `recovery` \| `analysis-completed` \| `analysis-failed` \| `job-failed` \| `manager-revoked` | |
| `recipient` | citext | |
| `model` | jsonb | Template values; no secrets except single-use tokens, which are removed once the email is sent |
| `status` | enum `queued` \| `sending` \| `sent` \| `failed` | |
| `attempt_count` | integer | 1–3 automatic attempts in total |
| `next_attempt_at` | timestamptz | |
| `sending_until` | timestamptz | Lease of the attempt in progress; committed before the relay is contacted |
| `last_error` | text | Shown to administrators; "Delivery uncertain" when the relay may have accepted the message |

**State transitions**: `queued → sending` (committed before contacting the relay);
`sending → sent`; `sending → queued` (the relay refused it, and fewer than 3 attempts were
made); `sending → failed` (the third refusal, or an uncertain acceptance: the connection
dropped after the message was handed over, or the lease expired while `sending`);
`failed → queued` (an administrator retries). An uncertain acceptance is never retried
automatically, so no recipient gets the same email twice without an administrator's decision
(research R17).

## Email Retry Receipt

Tracks one administrator retry of a failed delivery that supplied an `operationId` (see
[Management API: Email](contracts/management-api.md)).

| Field | Type | Rules |
|---|---|---|
| `email_delivery_id` | uuid → Email Delivery | Primary key with `operation_id` |
| `operation_id` | uuid | Supplied by the caller; resubmitting the same pair returns this receipt without queuing again |
| `status` | enum `queued` \| `sent` \| `failed` | `queued` from the retry until the attempts it started end (also while the delivery is `sending`); then `sent` or `failed` and never changed again |
| `created_at` | timestamptz | |

A later retry of the same delivery creates a new receipt; an earlier `failed` receipt stays
`failed`.

## Job Failure Recipient

The administrators captured when a job finally fails (research R11, FR-038a, FR-038b).

| Field | Type | Rules |
|---|---|---|
| `job_id` | uuid → Job | Primary key with `member_id` |
| `member_id` | uuid → Member | An active administrator with `notification_emails_enabled` on at capture time |
| `captured_at` | timestamptz | Written in the transaction that marks the job failed |
| `enqueued_at` | timestamptz | Null until the recipient's `job-failed` Email Delivery is inserted; set in the same transaction, which is the page checkpoint |

Later transactions enqueue recipients with a null `enqueued_at` in bounded pages, so a restart
resumes without duplicates.

## Access Denial

The audit trail for FR-005.

| Field | Type | Rules |
|---|---|---|
| `id` | uuid | |
| `occurred_at` | timestamptz | Entries are kept 90 days by default |
| `caller_kind` | enum `anonymous` \| `member` \| `manager` \| `job` | |
| `caller_id` | uuid | Null for anonymous callers |
| `operation` | text | The route template, without values |
| `reason` | enum `unauthenticated` \| `revoked` \| `forbidden` \| `out-of-scope` \| `expired` | |

## Data Protection Key

ASP.NET Core Data Protection keys persisted in PostgreSQL (research R2), with a
database-generated integer identity `id` as the primary key and `friendly_name` and
`xml` as the key data.

## Startup Marker

The initialization result for one Platform startup (research R8, R18). It is not a database
table: it must be readable before any migration has run. The `init` supervisor writes it as a
status file on a volume shared with `platform`, and the readiness gate reads it (see
[Operations: Readiness](contracts/operations.md#readiness)).

| Field | Type | Rules |
|---|---|---|
| `startup_id` | text | Identifies the Platform startup the result belongs to; a result for another startup is ignored |
| `state` | enum `running` \| `succeeded` \| `failed` \| `exited` | `succeeded` only after the supervisor confirms that `initialize` exited with code 0; `failed` when it exited naming a failed step; `exited` for any other nonzero exit |
| `failed_step` | text | Required when `failed`; the step named in contracts/operations.md `initialize` command |
| `written_at` | timestamptz | |

Only `succeeded` for the current `startup_id` can open readiness. A missing marker, or one that is
`running` or belongs to another startup, reports `initializing` with `check: bootstrap`; an
unreadable or malformed marker reports `dependency-unavailable` with `check: bootstrap`; `failed`
and `exited` report `initialization-failed`.

## Relationships

```mermaid
erDiagram
    MEMBER ||--o{ TEAM_ASSIGNMENT : "is assigned"
    TEAM ||--o{ TEAM_ASSIGNMENT : has
    TEAM ||--o{ MATCH : has
    MATCH ||--o{ VIDEO : has
    VIDEO ||--o{ ANALYSIS : "is analysed by"
    ANALYSIS ||--|{ JOB : contains
    JOB ||--o{ JOB_ATTEMPT : "is claimed as"
    STAFF_MANAGER_REGISTRATION ||--o{ JOB_ATTEMPT : claims
    ANALYSIS ||--o{ ARTIFACT : produces
    JOB_ATTEMPT ||--o{ ARTIFACT : uploads
    JOB_ATTEMPT ||--o{ JOB_ATTEMPT_EVENT : records
    JOB_ATTEMPT ||--o{ JOB_ATTEMPT_REJECTION : groups
    MEMBER ||--o{ ANALYSIS : requests
    MEMBER ||--o{ MEMBER_TOKEN : has
    MEMBER ||--o{ MEMBER_REFRESH_TOKEN : has
    VIDEO ||--o| MEDIA_DELETION : "is removed by"
    ARTIFACT ||--o| MEDIA_DELETION : "is removed by"
    EMAIL_DELIVERY ||--o{ EMAIL_RETRY_RECEIPT : "is retried as"
    JOB ||--o{ JOB_FAILURE_RECIPIENT : notifies
    MEMBER ||--o{ JOB_FAILURE_RECIPIENT : "is captured as"
```

## Authorization Rules

Authorization is enforced in layers and checked before any club data is read or changed
(FR-003). API policies select the credential scheme and
required role for each protected endpoint. `MemberValidationHandler` rechecks the member's
status, security stamp and, where required, administrator access; `StaffCredentialHandler`
validates the Manager registration or job attempt. Resource-scoped queries enforce read access:
for example, `CanCoachTeamQuery` requires an assignment to a non-archived team. Transactional
guards recheck authorization for protected writes: `CoachWriteAccess` rechecks the caller and
team or match scope, and `AdministratorWrite` rechecks administrator access before applying the
write in the same transaction.

| Caller | May access |
|---|---|
| Administrator (`is_administrator`) | All Management operations. On Client endpoints, exactly the same access as any other member (FR-004, FR-013). |
| Member on Client endpoints (coach) | Teams they are assigned to that aren't archived, and those teams' matches, videos, analyses and artifacts that aren't archived or deleted. Their own notification setting. |
| Staff Manager (active) | Its own registration, job discovery (only job ID, kind, resource needs and next attempt number), claiming, and releasing its own claims. Claimed inputs require the separate job credential for that attempt. |
| Job credential (open attempt) | That job's descriptor and input media, progress and outcome reports, and artifact uploads for that attempt. |
| Job credential (ended attempt with a stored outcome) | Only the mapped `POST /api/staff/v1/job/outcome` can replay that attempt's stored outcome unchanged; no ordinary job access. |
| Anyone else | Health endpoints and the sign-in, invitation and recovery flows. |
