# Research: Herberger Platform

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md)

Each decision resolves an open point from the plan's Technical Context or the spec's
Assumptions. Technologies already fixed by the
[Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) are not
re-evaluated here; these decisions only describe how to use them. Package versions are pinned
during implementation, and every compatibility assumption below is verified by an
integration test before it is relied on (constitution Principle IV).

## R1. Project layout inside `src/platform/src`

- **Decision**: Keep the six existing projects and add three libraries, each owning one area:
  - `Herberger.Platform.Domain`: entities, state machines (video, job, analysis), the access
    rules (administrator flag plus team assignments, FR-004), and the notification rules (FR-038a and FR-038b). It has
    no infrastructure dependencies.
  - `Herberger.Platform.Processing`: Workflow Core workflow definitions, job claiming and
    expiry, and supervision of `ffprobe` and FFmpeg for media inspection and preparation.
  - `Herberger.Platform.Email`: the email outbox, the MailKit sender and the Fluid templates.

  `Herberger.Platform.Api` remains the only executable that runs in production. It hosts
  HTTP endpoints, authentication, the built Management Web UI, and the one-shot
  `initialize` mode (R8).
- **Rationale**: `src/platform/src/README.md` requires one area per folder. Putting domain
  rules, workflows or email into `Api` or `Persistence` would give those projects two
  responsibilities (Principle VI). A pure `Domain` project lets the access and state rules be
  unit-tested in isolation (Principle VII).
- **Alternatives considered**: One `Herberger.Platform.Core` project: rejected because it
  mixes three areas. A separate initialization executable: rejected because one image with
  two modes keeps the Compose stamp smaller and guarantees that migrations and the
  application version match.

## R2. Member authentication

- **Decision**: Platform-managed accounts use ASP.NET Core Identity's core services (password
  hashing, security stamps, lockout and tokens). The user store is a custom
  implementation built on Dapper (no role store: administrator access is the
  `Member.is_administrator` flag); no Entity Framework stores are used.
  - The **Management Web UI** signs in with an HttpOnly, `Secure`, `SameSite=Strict` cookie and
    antiforgery tokens.
  - The **desktop Client** signs in with the ASP.NET Core bearer-token handler: a one-hour
    access token and a 14-day refresh token. Refresh tokens are stored only as SHA-256 hashes
    (Member Refresh Token in the data model) and rotate on every use, so sign-out can revoke one
    device's token.
  - **Every authenticated request** re-reads the member's status and security stamp from
    PostgreSQL. Revocation therefore takes effect on the next request (FR-008); 500 members
    make this indexed lookup cheap.
  - **Data Protection keys** are persisted in PostgreSQL through a custom `IXmlRepository`, so
    they survive restarts and are covered by database backups.
  - Invitation tokens expire after 7 days. Account-recovery tokens expire after 1 hour and can
    be used once.
- **Rationale**: The spec assumes Platform-managed accounts. Identity's core services are
  standard and well reviewed, and the Dapper stores follow the user's no-direct-EF preference
  and Principle III. Re-checking membership on each request meets the immediate-revocation
  requirement without a cache, which the architecture rules out.
- **Alternatives considered**: OpenIddict or another OAuth server: rejected as heavier than
  one club needs and dependent on EF or custom stores anyway. JWTs without a per-request
  check: rejected because revocation would wait until the token expires.

## R3. Staff Manager and job credentials

- **Decision**: Registering a Manager issues a 256-bit random secret, shown once. The Platform
  stores only its SHA-256 hash, together with the contributor's contact email. Claiming a
  job issues a separate 256-bit job credential, stored as a hash. It is bound to one job
  attempt. Ending the attempt stops ordinary job access (FR-029). An ended attempt with a
  stored outcome can use its credential only to replay the mapped `POST /job/outcome`, which
  returns that outcome unchanged (FR-031). Both credentials are sent as bearer tokens with
  distinct prefixes (`hm_` for Managers, `hj_` for jobs) and are checked against PostgreSQL on
  every request.
- **Rationale**: Random 256-bit secrets need only a fast hash. Checking the database on each
  request makes revocation and expiry immediate (User Story 5, scenarios 2, 6 and 7). Binding
  a credential to one attempt keeps it from granting access to a later attempt. The replay
  exception lets the original caller recover the result of a report whose response was lost
  without creating another artifact or advancing the workflow again.
- **Alternatives considered**: Signed, self-contained job tokens: rejected because they
  cannot be revoked before they expire. Client certificates for Managers: rejected as too
  complex for contributors to operate.

## R4. Contract format, location and versioning

- **Decision**: Contracts are written first as OpenAPI 3.1 documents committed under
  `src/shared/platform-api`:
  - `client.v1.openapi.yaml` for the desktop Client.
  - `staff.v1.openapi.yaml` for the Staff Manager and Staff SDK.

  The Management Web UI's own endpoints are not shared, because no other component consumes
  them, but they are still documented contract-first (constitution Principle VI): the OpenAPI
  document is committed in the Platform as
  `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`. Versions appear
  in the URL path (`/api/client/v1`, `/api/staff/v1`, `/api/management/v1`). A request for an
  unknown or retired major version returns HTTP 400 with
  the problem type `unsupported-version` (FR-007). Contract tests compare the OpenAPI document
  the Platform generates for each prefix with its committed file, and validate real responses
  against it.
- **Rationale**: Writing the contract first keeps the Platform's ownership explicit
  (FR-006), and a drift test catches changes nobody intended. Path versions are visible and
  easy to route; older consumers get a clear error.
- **Alternatives considered**: Generating the contract from code only: rejected because the
  published file would then follow the code instead of governing it. Header-based versions:
  rejected as harder to see in logs and proxies.

## R5. Uploads and artifacts

- **Decision**: Uploads use upload sessions. The caller creates a session, sends numbered
  parts of 8–64 MiB, and then completes the session. Each part is streamed directly into an
  S3 multipart-upload part, so the Platform never buffers a whole file. Re-sending a part
  replaces it, which makes retries safe. Client completion returns `202` with the video ID
  for pending inspection (FR-019); playback requires acceptance. Staff Containers use their
  job credential and specify `kind` and `contentType`: `detection-results` with
  `application/json`, or `overlay-video` with `video/mp4`. Staff completion returns `200`
  with a completed upload receipt; only acceptance of a successful job outcome referencing
  the upload publishes the artifact (FR-031). Repeated completion returns the original
  result while the caller remains authorized. Callers can cancel open sessions; sessions
  inactive for 24 hours are aborted and their parts removed.
- **Rationale**: This mechanism needs no extra dependency, maps one-to-one onto S3 multipart
  uploads, and makes interrupted uploads resumable.
- **Alternatives considered**: The tus protocol through `tusdotnet`: rejected because it adds a
  dependency and its own storage abstraction. Presigned direct uploads: rejected because
  callers must never reach the object store directly (FR-022).

## R6. Media reads

- **Decision**: An endpoint authorizes each media read, then `MediaReadForwarder` uses YARP's
  `IHttpForwarder` to forward GET or HEAD to a method-specific, 60-second presigned URL on the
  internal object-store network. `Range`, `If-Range` and conditional headers pass through.
  Successful GET bodies stream, including `206 Partial Content` for range reads; HEAD is
  bodyless. The forwarder preserves media metadata such as `ETag` but strips `x-amz-*`,
  `Server`, `Location`, `Content-Location` and `Link` from copied response headers.
  It never forwards store error bodies: GET returns Platform-authored problems for failed
  preconditions (`412`) and unsatisfiable ranges (`416`), while HEAD returns those statuses
  without a body. Both retain `Content-Range: bytes */length` on `416` when supplied by storage.
  A cancelled request cancels the upstream request. See
  [Media reads](contracts/http-conventions.md#media-reads).
- **Rationale**: This meets FR-023 (authorized, seekable, no full-file buffering) with the
  selected proxy. The presigned URL never leaves the Platform.
- **Alternatives considered**: Copying the object stream through the S3 SDK: rejected because
  it reimplements range handling. Redirecting the caller to a presigned URL: rejected because
  it exposes the object store.

## R7. Workflow Core usage and recovery

- **Decision**: Workflow Core runs embedded in the Platform with PostgreSQL persistence in its
  own `wfc` schema. Its PostgreSQL provider uses EF Core internally; this is a library
  dependency, not direct EF use in Platform code. Two workflow definitions exist:
  - **Media intake**: inspect the upload, prepare derived media, then accept or reject the
    video.
  - **Analysis**: create a detection job and wait for `job-attempt-ended` events keyed by job
    ID until the job succeeds or fails permanently. On detection success, create a render
    job and wait the same way. On render success, complete the analysis. A final failure
    or a withdrawal ends the workflow.

  Job claiming, expiry and attempt counts live in Platform tables accessed with Dapper, not in
  Workflow Core. A hosted service checks claims every 30 seconds using the Platform's
  injectable `TimeProvider` (so tests stay deterministic). After 5 minutes without progress
  it ends the attempt as `expired` and publishes `job-attempt-ended` for the job (FR-030).
  Outcomes are idempotent per attempt: the first outcome is stored, and a repeated report
  returns the stored result without publishing another event (FR-031). Independently of
  outcome reports, the reconciler can publish another `job-attempt-ended` wake-up for
  unconsumed job state, and the withdrawal dispatcher uses the same event for queued
  withdrawals. The workflow re-reads persisted state on each wake-up, so replay does not
  advance it twice (FR-027, FR-031). Workflow Core uses its default single-node lock and queue
  providers, which match the one-Platform-per-stamp deployment.
- **Rationale**: This is the selected embedded engine. Persisted workflows resume after a
  restart (User Story 6). Keeping claims in Platform tables makes the 5-minute and 3-attempt
  rules explicit, testable and independent of the engine's internals.
- **Alternatives considered**: Modelling claims as Workflow Core activities: rejected because
  activity tokens don't support the per-attempt credential and resource-needs rules. A
  database-only state machine without Workflow Core: rejected because it contradicts the
  selected architecture.
- **Risk**: Workflow Core's compatibility with .NET 10 and its PostgreSQL provider must be
  confirmed by an integration test early in implementation. If that test fails, the outcome
  is recorded as an architecture change under Principle V; no replacement is chosen silently.
- **Verified by a compatibility test**: Workflow Core 3.23 with its PostgreSQL provider persists a waiting
  workflow and resumes it in a new host on .NET 10. Its EF Core migrations are generated for the
  library's `wfc` schema; a custom schema name makes EF Core 9 refuse to start with "pending model
  changes", so the Platform keeps `wfc`. This is a naming detail, not an architecture change: the
  workflow state still lives in its own PostgreSQL schema.

## R8. One-shot initialization and readiness

- **Decision**: The Platform image has two modes:
  - `initialize` runs the FluentMigrator migrations, ensures the media bucket exists and is
    private, ensures a first-administrator invitation exists, then exits with 0 on success or
    non-zero on failure.
  - The default mode serves requests.

  In Compose, the Platform listener starts after PostgreSQL and RustFS are healthy. The `init`
  supervisor runs a separate one-shot `initialize` process for each Platform start, including
  automatic restarts. Readiness requires that process to exit with code 0 for the current
  startup attempt and that the database schema version match the latest migration the Platform
  ships. The `/health/ready` JSON probe reports `initializing` when initialization is incomplete
  and `initialization-failed` for a mismatched schema or failed startup step. It instead reports
  `dependency-unavailable` with `check: bootstrap` when it cannot read the current startup
  marker, `check: postgres` when the PostgreSQL probe fails, or `check: object-store` when the
  object-store probe fails. Ordinary requests rejected by the gate receive `503 not-ready` with
  `Retry-After` instead, regardless of the probe status. An unreadable startup marker closes the
  gate even after readiness; once readiness is established, ordinary operations handle PostgreSQL
  and object-store outages themselves (FR-035, FR-039; see
  [Operations: Readiness](contracts/operations.md#readiness)). In local Aspire development,
  `WaitForCompletion(initialize)` instead holds Platform startup until the separate initialization
  resource finishes successfully.
- **Rationale**: Starting the Compose listener before initialization completes makes failures
  diagnosable through health endpoints without serving ordinary requests or accepting a prior
  startup's result. Already-applied migrations do nothing, which meets FR-036.
- **Alternatives considered**: Migrating when the Platform starts: rejected because the
  architecture requires a separate one-shot gate. A separate migration image: rejected in R1.

## R9. Secrets, configuration and TLS

- **Decision**: Compose mounts secrets as files under `/run/secrets`, and the Platform reads
  them with the key-per-file configuration provider. Options are validated when the Platform
  starts. A missing secret stops startup with a message that names the secret but never shows
  its value (User Story 1, scenario 3). Kestrel terminates TLS using an operator-supplied
  certificate secret. An operator who already runs a reverse proxy can set trusted
  forwarded-headers mode instead. Logs redact secrets and credentials.
- **Rationale**: Key-per-file secrets are what the architecture selects. Terminating TLS in
  Kestrel adds no container to the stamp.
- **Alternatives considered**: An extra reverse-proxy container: rejected because it adds an
  operational component. Environment-variable secrets: rejected because they leak through
  process listings and container inspection.
- **Addendum (Azure deployment)**: Stamps that should obtain and renew certificates themselves
  can add the optional `compose.caddy.yaml` override: Caddy terminates TLS with Let's Encrypt and
  the Platform runs in trusted forwarded-headers mode. The base stamp keeps its four services, and
  operator-supplied certificates and own proxies stay supported. In-Platform ACME was rejected:
  YARP doesn't manage certificates, and the Kestrel integration it documented (LettuceEncrypt)
  is archived.

## R10. Media inspection, preparation and limits

- **Decision**: The intake workflow uses `ffprobe` to record the container, codecs, duration,
  resolution and frame rate. For inspection and preparation, `FfmpegSupervisor` gives `ffprobe`
  and FFmpeg a loopback HTTP range endpoint provided by `MediaSourceRead`. The relay, not the
  subprocess, uses the presigned S3 URL to stream source bytes and observe upstream read
  failures. Intake retries when the source read fails rather than rejecting the video. If the
  tool times out without a known source failure, `MediaSourceRead` probes a one-byte range to
  distinguish source unavailability from a tool timeout with a readable source.
  Intake accepts H.264 video with AAC audio or no audio, in MP4, MOV or MKV, up to 4 hours,
  up to 3840×2160 pixels, and up to 20 GiB. These limits can be changed in operator configuration.
  - **Preparation** remuxes the video into a fast-start MP4 (FFmpeg stream copy, no
    re-encoding) when needed, and stores it as the playback rendition.
  - **Rejected videos** get a reason and a next step. For example: "Unsupported codec: import
    the video through the Client so it can be converted."
  - **Concurrency**: at most 2 FFmpeg or `ffprobe` processes run at once. Each runs with a
    timeout, and its exit code and error output are recorded.
- **Rationale**: Converting camera footage happens in the Client before upload. The Platform
  only verifies and remuxes, which keeps its CPU use low on modest stamp hardware
  (Principle IX). Detection and rendering stay in Staff Containers (FR-032).
- **Alternatives considered**: Transcoding on the Platform: rejected as CPU-heavy and a
  duplicate of Client-side normalization. Accepting any codec: rejected because playback in
  the Client would become unpredictable.

## R11. Email delivery

- **Decision**: Email goes through an outbox in PostgreSQL. Other notification triggers write
  directly to the outbox in their event transaction. For a final job failure, the terminal
  transaction instead captures the eligible opted-in administrators at failure time. Later
  transactions enqueue one outbox row per captured recipient in bounded pages, checkpointing
  each page atomically with its inserts so processing can resume without duplicates.
  A hosted dispatcher sends queued messages
  through MailKit to the configured SMTP relay. A message gets at most 3 automatic attempts in
  total: the first send, then retries after 1 and 5 minutes. An uncertain relay acceptance is
  never resent automatically (R17). After that the message is marked failed and shown in the
  Management Web UI, where an administrator can retry it (FR-011). No email is sent about a
  failed delivery. Templates are Fluid (Liquid) files embedded in `Herberger.Platform.Email`,
  rendered as HTML and plain text. Template values are HTML-encoded and include no
  user-supplied HTML, so no HTML sanitizer is needed; the sanitizer remains unselected.
  Recipients are chosen by the domain notification rules (FR-038a), and member preferences
  are checked in the triggering transaction, at enqueue or at recipient capture (FR-038b).
- **Rationale**: The triggering action never waits for the mail relay (edge case). Committing
  the outbox rows or the recipient snapshot with the event ensures no notification is lost
  and none is sent for a rolled-back change.
- **Alternatives considered**: Sending email during the request: rejected because the action
  would fail or wait whenever the relay does. Sending without automatic retries: rejected
  because a short relay outage would then require manual work from administrators.

## R12. Data access conventions

- **Decision**: `Herberger.Platform.Persistence` uses CQRS-style command and query classes
  with Dapper and Npgsql. Each class has a matching, co-located `.sql` file compiled as an
  embedded resource, loaded through one shared `SqlResource` helper. Lists use keyset (cursor)
  pagination: 50 items per page by default and 100 at most (FR-021). Writes that must happen
  together share an explicit transaction. A fresh stamp starts with an invited first
  administrator. After activation, administrator demotions and revocations are serialized by
  a transaction-scoped PostgreSQL advisory lock (`AdministratorWrite`); `MembersEndpoints`
  counts active administrators under that lock and rejects a change that would remove the
  last one (FR-012). Single-claim writes use guarded `UPDATE` statements that return the
  number of affected rows.
- **Rationale**: This follows Principle III and the user's preferred embedded-SQL convention.
  Keyset pagination stays fast on large tables. Guarded updates make SC-010 (exactly one
  successful claim) deterministic.
- **Alternatives considered**: Offset pagination: rejected because it slows down on deep pages
  and can skip or repeat rows while data changes. Repository abstractions over EF: rejected by
  the architecture and the user's preference.

## R13. Errors, auditing and observability

- **Decision**: Every Platform HTTP error response with a body uses an RFC 9457 problem
  document with a stable `type`, a user-safe `title` and `detail`, and a `traceId`; it never
  contains stack traces or internal identifiers (FR-017). The exception is the `503`
  status report from `GET /health/ready`: it uses `application/json` with string `status`
  and `check` fields (FR-039). Ordinary requests rejected by the readiness gate still receive
  `503 not-ready` with `Retry-After` (FR-035). HEAD errors have no body, as specified in
  [HTTP conventions](contracts/http-conventions.md#errors); see R6 for media error statuses
  and headers. Missing, invalid, revoked or expired credentials return `401 unauthenticated`.
  An authenticated caller without permission receives `403 forbidden` when the resource's
  existence isn't sensitive. A concealed resource returns `404 not-found`, the same response
  as a missing resource (FR-005). These denials are written to the `access_denial` audit
  table, which administrators can view; entries are kept 90 days by default. The
  [Staff job outcome endpoint](contracts/staff-api.md#job-endpoints-job-job-credential) also
  audits out-of-scope artifact upload references. It returns a non-disclosing `409 conflict`
  without distinguishing a missing upload from one outside the attempt's scope. Aspire
  service defaults provide OpenTelemetry logs, metrics and traces, plus `/health/live` and
  `/health/ready` checks. In production, logs are written as structured JSON to standard
  output; OTLP export of logs, metrics and traces is enabled only when the operator sets
  `OTEL_EXPORTER_OTLP_ENDPOINT` ([operations](contracts/operations.md#configuration-environment)).
  Secrets, credentials and media content are never logged.
- **Rationale**: This meets FR-005 and FR-017 and the constitution's rule against exposing
  internal details. Standard telemetry supports operators without adding a service: a stamp
  needs no collector, and an operator who runs one points the Platform at it.
- **Alternatives considered**: Logging denials only: rejected because administrators could not
  review them in the Web UI.

## R14. Management Web UI

- **Decision**: React, TypeScript in strict mode, and Vite, with React Router for navigation.
  The UI calls the Management endpoints with the authentication cookie. It uses no UI
  framework that would conflict with the Client; shared interaction patterns, terminology and
  visual conventions are documented once in `docs/ux-conventions.md`, which the Client also
  follows (Principle VIII). The production build is emitted into the `Api` project's static
  web root at build time and served with cache-busting file names; there is no separate
  container (FR-014). Every action shows pending feedback immediately and reports a final
  result (FR-016).
- **Rationale**: Uses the selected stack. A shared conventions document is the only way to
  share UX rules, because `src/shared` holds contracts only.
- **Alternatives considered**: A shared component package under `src/shared`: rejected by the
  layout spec, which allows contracts only there.

## R15. Testing and quality tooling

- **Decision**:
  - **.NET tests**: xUnit v3. Integration tests run against real PostgreSQL and RustFS through
    Testcontainers, never mocks (FR-044). API tests use `WebApplicationFactory`.
  - **Contract tests**: they check generated OpenAPI against the committed contract and
    validate real responses against the contract schemas (FR-041).
  - **Time**: tests use `FakeTimeProvider` instead of the wall clock.
  - **Management Web UI tests**: Vitest and Testing Library for components; Playwright with
    `@axe-core/playwright` for end-to-end and WCAG 2.2 AA checks (SC-007); Playwright timings
    for SC-006. The keyboard-only administration walkthrough runs in the default suite with
    deterministic fixtures (R18).
  - **Quality gates**: `Directory.Build.props` enables nullable references, .NET analyzers
    and warnings as errors. `.editorconfig` and `dotnet format --verify-no-changes` check
    formatting. ESLint, Prettier and `tsc --noEmit` check the UI. The block's
    `src/platform/actions/{prepare,build,test}` run every check on their own, locally or in any
    pipeline (Principle VI).
- **Rationale**: These satisfy Principles VI and VII directly. Testcontainers gives real
  dependencies on any machine that has Docker.
- **Alternatives considered**: Aspire's testing host for all integration tests: kept only for
  a smoke test of the full local orchestration (User Story 7), because Testcontainers is
  faster and isolates each test class.

## R16. Performance targets

- **Decision**:
  - **UI responsiveness**: Management Web UI actions acknowledge input within 100 ms;
    95% complete within 1 s (SC-006).
  - **Media**: a range request returns its first byte within 500 ms, leaving room for the
    Client to start playback within 2 s (SC-005), under each of two reference network profiles applied to the stamp's Client traffic: a wired club LAN (100 Mbit/s, 5 ms added round-trip latency) and club Wi-Fi (50 Mbit/s, 20 ms added round-trip latency, 0.1% packet loss). Toxiproxy in front
    of the Platform on the Compose stamp applies each profile.
  - **Recovery**: workflows resume within 60 s of readiness (SC-004).
  - **Resource budget**: the Platform container stays under 1 GiB of memory with 2 FFmpeg
    processes and 10 active Managers.

  - Playwright `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts`
    gates visible Management acknowledgement and completion (quickstart §6).
  - `src/platform/actions/test/performance.py`
    runs k6 against a disposable Compose stamp: Management HTTP reads complete within 1 s
    at p95; under each reference network profile, the first byte of a range read arrives
    within 500 ms and authenticated playback and seek each start within 2 s. The script also gates cgroup peak memory, OOMs and
    restarts, and requires two live FFmpeg or ffprobe processes to overlap an authenticated
    batch from ten distinct Staff Managers (quickstart §6).
  - [`WorkflowRecoveryTests.cs`](../../src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs)
    and `ComposeStampSmokeTests.cs` in the same project's `Deployment` folder
    enforce the 60-second readiness-to-recovery budget on a restarted host and Compose stamp,
    respectively (quickstart §4).

  These thresholds fail the corresponding automated checks when missed. They are planning
  baselines, not support claims.
- **Rationale**: These turn the spec's success criteria into budgets the Platform can measure
  (Principle IX).
- **Alternatives considered**: No resource budget: rejected because stamps run on modest
  hardware.

## R17. Decisions on questions the spec leaves open

The spec fixes the behavior below only up to a quality word or an edge case. Each decision
picks the reading that keeps the spec's intent and the published contracts consistent.

- **Email after an uncertain relay acceptance** (FR-038a, "one email"):
  - **Decision**: At most one automatic delivery. The dispatcher commits `sending` with a lease
    before it contacts the relay. A refusal is retried automatically. When acceptance can't be
    confirmed (the connection drops after the message was handed over, or the Platform stops
    while `sending`), the delivery becomes `failed` with "Delivery uncertain" and is never resent
    automatically. An administrator can retry it like any failed delivery (FR-011).
  - **Rationale**: A duplicate notification can't be taken back; an uncertain one is visible
    and recoverable in the existing failed-delivery flow.
  - **Alternatives considered**: Retrying automatically: rejected because it can send the
    same email twice without anyone deciding to.
- **Automatic email attempts** (R11):
  - **Decision**: 3 attempts in total: the first send, then retries after 1 and 5 minutes.
  - **Rationale**: Matches "up to 3 automatic attempts" in the data model and the 3-attempt
    rule for jobs.
  - **Alternatives considered**: The first send plus 3 retries: rejected as a fourth attempt
    the data model doesn't allow.
- **Management sign-out** (FR-002, FR-003):
  - **Decision**: `POST /auth/sign-out` clears the cookie with or without a valid session and
    needs no antiforgery header. It is an explicit exception to the session and antiforgery
    rules.
  - **Rationale**: Signed-in members without administrator access and stale sessions must
    always be able to sign out. Signing someone out changes no club data.
  - **Alternatives considered**: Requiring a session and antiforgery: rejected because it
    traps exactly the users who most need to sign out.
- **Client logout** (FR-002, FR-006):
  - **Decision**: `POST /auth/logout` takes `{ refreshToken }` and needs no bearer token. It
    revokes that device's refresh token and always returns `204`.
  - **Rationale**: A device must be able to sign out after its short-lived access token has
    expired; `204` for any token reveals nothing about token validity.
  - **Alternatives considered**: Requiring a current bearer token: rejected because an
    expired access token would block logout.
- **Concurrency of a member's own notification setting** (FR-038b, FR-007):
  - **Decision**: The setting is a single boolean owned by the member; the last write wins
    and no `If-Match` is needed in either API. It is a documented exception in the
    [HTTP conventions](contracts/http-conventions.md#concurrency).
  - **Rationale**: Only the member edits it, and a lost update is corrected by the member's
    next toggle.
  - **Alternatives considered**: Versioned updates: rejected as friction without protecting
    anything.
- **Archiving a match** (FR-007, FR-018, FR-026):
  - **Decision**: Archive requires `If-Match` like every other update. Archiving an already
    archived match returns `204` without checking the version.
  - **Rationale**: Archiving withdraws analyses and hides media, so it must not act on a
    stale view; repeating a completed archive is harmless.
  - **Alternatives considered**: An unversioned, idempotent archive: rejected as inconsistent
    with the general concurrency rule.
- **Staff report text** (FR-029, FR-031, FR-033):
  - **Decision**: Progress reports carry only a percentage, and outcomes carry no free text.
    The Platform writes the failure reason itself from the known cause (reported failure,
    unmet resource needs, expired claim, released claim, ran out of attempts).
  - **Rationale**: Staff run on hardware the club doesn't control. Their text is untrusted and
    must never become a reason shown to coaches; a field the Platform ignores would only
    mislead Staff implementers.
  - **Alternatives considered**: Storing bounded diagnostic text: rejected because nothing in
    the spec consumes it and it would need sanitizing.
- **Coach-visible status between job attempts** (User Story 4, scenario 4; FR-030, FR-033):
  - **Decision**: A failed attempt that is retried returns the analysis to `waiting`;
    `failureReason` is set only when the analysis finally fails. There is no separate retry
    indicator.
  - **Rationale**: Scenario 4 describes the final failure, which is the only state the coach
    must act on; `stage` and `stageChangedAt` already show progress.
  - **Alternatives considered**: An intermediate "retrying" indicator: rejected as contract
    surface the spec doesn't ask for.
- **Analysis results visible to administrators** (FR-013, FR-033):
  - **Decision**: Management shows stage, timing, failure reason and each artifact's kind and
    size, not artifact content.
  - **Rationale**: Reviewing results is coaching work, which stays in the Client.
  - **Alternatives considered**: Showing artifact content: rejected by FR-013.
- **Stored outcome after withdrawal** (User Story 5, scenario 6; FR-029, FR-031):
  - **Decision**: Withdrawal ends every use of a job credential except repeating an outcome
    report that was already stored, which returns the stored outcome unchanged.
  - **Rationale**: Scenario 6 lists withdrawn jobs among the finished ones that still allow
    this replay; returning a stored outcome discloses and changes nothing.
  - **Alternatives considered**: Ending replay on withdrawal: rejected because it contradicts
    scenario 6.
- **Evidence that closes the acceptance checks** (Principles IV, VII):
  - **Decision**:
    - **Release acceptance checks** (SC-002, the assistive-technology review of SC-007,
      SC-008; [quickstart](quickstart.md) §7): each needs a person, for the reason its check
      states. They are carried out at the Release level and recorded in
      `docs/platform-release-checklist.md`, and never block a merge. Before merge, the automated
      evidence is the Compose smoke test (SC-002), axe and the keyboard-only tests of every
      administrative task (SC-007), and the administration e2e tests (SC-008).
    - **Media latency** (SC-005): this feature's gate is the k6 check on the Compose stamp under
      both reference network profiles (R16). The measurement on a club's own network and
      playback device is a release acceptance check (quickstart §8).
    - **Release qualification** (FR-045, Principle IV): the feature ships the release
      checklist and makes no support claim. A release run and its published matrix belong to
      the release.
    - **Staff consumers** (User Story 5, scenario 4; User Story 7, scenario 2): the Platform-side
      contract tests close this feature. Evidence from a real container handoff and the real
      SDK belongs to the Staff features, which the spec puts out of scope.
    - **Full integration suite** (Principle VII): it must finish within 30 minutes on the CI
      runner, using parallel test collections that share one container per collection. A run
      that doesn't finish counts as a failed run, not as missing evidence.
  - **Rationale**: Each check names who closes it, when and with what evidence, so none is
    left open at merge.
  - **Alternatives considered**: Carrying the person-only checks out in every pull request
    review: rejected because a merge would then wait for a person (Principle VII) and the checks
    would repeat for every change instead of once per release.

## R18. Cross-cutting rules for every endpoint and screen

These rules apply across the feature from the first task, so each new endpoint or screen gets
them when it is built rather than in a later pass.

- **Errors and diagnostics** (FR-017, R13):
  - Every failure returns a Platform-authored problem `detail` saying what the caller can do
    next. Validation problems list each field in an `errors` map, and the UI shows each error at
    its field.
  - Object-store, S3 SDK, multipart and FFmpeg failures are reported without keys, URLs,
    request IDs or raw tool output. Logs and traces redact credentials, including invitation
    and recovery tokens in request paths.
  - The known cause of a final analysis failure is kept as its user-safe reason (R17).
- **Media** (FR-019 to FR-023, R5, R6):
  - Every media `GET` has a matching `HEAD` with the same access rules and headers.
  - Upload parts stream directly to the object store and are never buffered in full.
    Completing an upload never publishes it (R5).
  - Deleting media removes every stored object of the video and its analyses, including
    playback renditions and artifacts. Cleanup confirms each removal and reports progress.
- **Asynchronous feedback in the Management Web UI** (FR-016, SC-006):
  - Every submission (forms, dialogs, editors, list filters and paged reads) shows pending
    feedback within 100 ms and always ends in a final result, including for an earlier draft
    the user has replaced and for a retried first page during live updates.
  - A lost response is reconciled by reading the exact record by ID; submissions are never
    replayed automatically.
  - Live lists recover after an interrupted page load and reload explicitly after an
    operation.
- **Accessibility and wording in the Management Web UI** (FR-015, SC-007, Principle VIII):
  - Automated axe scans cover every page, and a keyboard-only walkthrough covers every
    administrative task. Both run in the default suite with deterministic fixtures (fake
    clock, seeded sessions), never quarantined or retried.
  - Pages reflow at 320 CSS pixels; pointer targets are at least 24×24 pixels; accessible
    names contain the visible label.
  - Direct entry to a page puts the first keyboard stop on its main heading. When a status
    check replaces a control, focus moves to its result. Failures are announced assertively.
  - Destructive actions ask for confirmation, and the confirm button names the action; this
    includes removing administrator access. Empty lists explain what to do next, unknown
    routes offer a way back, and permission denials name an administrator to contact without
    disclosing whether a resource exists.
  - Artifacts and Staff Managers use the same labels as the Client and `docs/ux-conventions.md`.
- **Security and auditing** (FR-003, FR-005, R2, R13):
  - Sign-in lockout state is persisted, so a restart doesn't reset it.
  - Access Denials are kept across restarts; a transient failure to write one is retried
    rather than dropped. Rejected invitation and recovery links are recorded as denials.
  - The antiforgery header is named in the Management contract. Fallback routes for an
    unknown version list the supported versions.
  - Authorization has one live implementation per rule and no unused parallel code.
- **Operation and tests** (FR-035, FR-036, User Story 6, Principle VII):
  - The startup marker distinguishes a successful `initialize` exit, a failed step, and an
    uncategorized process exit; only a successful exit for the current startup opens
    readiness.
  - Completed results and durable job checkpoints survive a restart, which the Compose restart
    test checks.
  - Test service images are pinned by digest, and a documented local sequence reproduces the
    CI checks from a clean checkout.
  - Memory stays within the R16 budget under concurrent video intake and Staff load.
- **Rationale**: Each rule follows from the spec and the constitution. Building them into
  each task avoids reworking every endpoint and screen after the fact.
- **Alternatives considered**: Leaving them to convergence after implementation: rejected
  because that turns into one round per occurrence across the whole feature.

## R19. Job correlation and diagnosis

- **Decision**: Each job attempt gets a W3C trace ID when it is claimed, stored as
  `JobAttempt.trace_id` and returned by the claim and by `GET /job`. The Staff Manager and the
  job send it as `traceparent` on every Staff API call, and the Platform writes every log entry
  for the attempt under it, also when a call omits or changes the header
  ([Staff API: Correlation](contracts/staff-api.md#correlation)).
- **Rationale**: Principle XI requires one correlation ID across the Platform, Staff Manager
  and Staff jobs. W3C Trace Context needs no shared infrastructure across machines and matches
  the OpenTelemetry logs and traces the Platform already writes (T034).
- **Alternatives considered**: The attempt ID as correlation ID: rejected because
  OpenTelemetry tooling does not understand it, so traces and logs would not line up. A
  Platform-only trace: rejected because it does not reach the Staff logs.
- **Decision (job logs)**: A job may upload one log per attempt (`job-log`, `text/plain`, at
  most 10 MiB) through the existing upload sessions before reporting its outcome. The Platform
  stores it privately with the attempt; only administrators read it in Management, next to the
  attempt's failure reason and trace ID. Outcome reports still carry no free text (R17).
- **Rationale**: Principle XI requires a job failure's correlated logs to be retrievable through
  the Platform. Tool errors need their actual output, and a separate private object reaches
  neither coaches nor outcome reports.
- **Alternatives considered**: Structured diagnostic events with fixed codes: rejected because
  codes cannot explain unexpected tool errors. Platform-side logs only: rejected because a
  failure inside the job would still need the Staff machine.
- **Decision (attempt history)**: The Platform records each attempt's history in the database
  (`job_attempt_event`): the claim, each upload, claim expiry and the outcome, written in the
  same transaction as the change. Progress reports are grouped on the attempt itself
  (`progress_report_count`, `first_progress_at`, `last_progress_at`, `progress_percent`), which
  the claim renewal already updates. Rejected calls made with the job credential, or by the
  Manager holding the claim, are grouped per attempt and problem `type`
  (`job_attempt_rejection`) with a count and the first and last time; a Manager naming an
  attempt it does not hold goes to the access-denial audit instead. Administrators read it with the trace ID next to the job log
  (`GET /job-attempts/{attemptId}/history`). It is removed with the video (FR-026, FR-033).
- **Rationale**: Principle XI requires the Platform's own entries for a failure to be
  readable without shell access to the stamp. The database already holds these events, so the
  history needs no log store; grouping progress reports and rejections keeps it bounded
  however often a job reports or retries a rejected call (Principle IX). Grouping progress on
  the attempt row keeps one representation of progress (Principle X). Only the claim holder's
  rejections enter a history, so another Manager cannot write into it.
- **Alternatives considered**: Reading container output on the host: rejected because it needs
  shell access. A log store inside the stamp: rejected because it adds a component (Principle
  X). One event per progress report: rejected because a job may report as often as it likes.
  Individual rejection rows with a cap: rejected because a cap drops the most recent
  failures, which matter most.
