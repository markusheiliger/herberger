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
- **Verified (T013)**: Workflow Core 3.23 with its PostgreSQL provider persists a waiting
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
  through MailKit to the configured SMTP relay, retrying automatically up to 3 times
  (after 1, 5 and 15 minutes). After that the message is marked failed and shown in the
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
  `/health/ready` checks.
- **Rationale**: This meets FR-005 and FR-017 and the constitution's rule against exposing
  internal details. Standard telemetry supports operators without adding a service.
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
    `@axe-core/playwright` for focused keyboard/focus tests and axe scans of selected pages and
    states, plus real sign-in through flows such as the job-failure email deep link. The live
    keyboard-only administration walkthrough is quarantined under #9 (see
    [plan: Complexity Tracking](plan.md#complexity-tracking)). Full WCAG 2.2 AA and all-task
    keyboard verification remain [manual acceptance](quickstart.md#72-management-web-ui-accessibility-review-sc-007)
    (SC-007). Playwright timings cover SC-006.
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
  - **Media**: a range request returns its first byte within 500 ms on the local network,
    leaving room for the Client to start playback within 2 s (SC-005).
  - **Recovery**: workflows resume within 60 s of readiness (SC-004).
  - **Resource budget**: the Platform container stays under 1 GiB of memory with 2 FFmpeg
    processes and 10 active Managers.

  - [Playwright `e2e/performance.spec.ts`](../../src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts)
    gates visible Management acknowledgement and completion (quickstart §6).
  - [`src/platform/actions/test/performance.sh`](../../src/platform/actions/test/performance.sh)
    runs k6 against a disposable Compose stamp: Management HTTP reads complete within 1 s
    at p95, the first byte of a range read arrives within 500 ms, and authenticated playback
    and seek each start within 2 s. The script also gates cgroup peak memory, OOMs and
    restarts, and requires two live FFmpeg or ffprobe processes to overlap an authenticated
    batch from ten distinct Staff Managers (quickstart §6).
  - [`WorkflowRecoveryTests.cs`](../../src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs)
    and [`ComposeStampSmokeTests.cs`](../../src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs)
    enforce the 60-second readiness-to-recovery budget on a restarted host and Compose stamp,
    respectively (quickstart §4).

  These thresholds fail the corresponding automated checks when missed. They are planning
  baselines, not support claims.
- **Rationale**: These turn the spec's success criteria into budgets the Platform can measure
  (Principle IX).
- **Alternatives considered**: No resource budget: rejected because stamps run on modest
  hardware.
