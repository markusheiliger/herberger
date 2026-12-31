---

description: "Task list for the Herberger Platform"
---

# Tasks: Herberger Platform

**Input**: Design documents from `specs/20261221-210832-herberger-platform/`

**Prerequisites**: [plan.md](plan.md) (required), [spec.md](spec.md) (required for user stories),
[research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/),
[quickstart.md](quickstart.md)

**Tests**: Included. Constitution Principle VII requires automated tests with every behavior
change, and the spec requires contract, access-control, initialization and integration tests
(FR-041 to FR-044). The tests named in the [quickstart](quickstart.md) §2 scenario table, and
the automated checks in §3–6, each have a task. Within each story, write the tests first and
confirm that they fail before implementing.

**Organization**: Tasks are grouped by user story so each story can be implemented and tested
on its own. Every task is completable and verifiable without a person (Principle VII). Success
criteria that only a person can verify (SC-002, the assistive-technology review of SC-007,
SC-008, and SC-005 on a club's network) are the release acceptance checks in
[quickstart.md](quickstart.md) §7–8; they are carried out at the Release level, never block a
merge, and no task asks anyone to perform, observe or time anything.

**Design rules**: the decisions in [research.md](research.md) R17 and the cross-cutting rules in
R18 apply to every task that builds the endpoint, screen, service or test they concern. Tasks
cite them where they apply; a task that adds an endpoint or screen follows R18 from the start
rather than in a later pass.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an unfinished task)
- **[Story]**: The user story the task belongs to (US1 to US7 in [spec.md](spec.md))
- Every task names the exact files it creates or changes

## Path Conventions

All paths are relative to the repository root (plan.md Project Structure):

- **Platform projects**: `src/platform/src/Herberger.Platform.<Area>/` for `Domain`,
  `Processing`, `Email`, `Persistence`, `Storage`, `Api`, `ManagementUi`, `AppHost` and
  `ServiceDefaults`.
- **Tests**: `src/platform/tests/unit/Herberger.Platform.UnitTests/`,
  `src/platform/tests/integration/Herberger.Platform.IntegrationTests/` (including the k6
  scripts in `performance/`) and `src/platform/tests/contract/Herberger.Platform.ContractTests/`;
  Management Web UI end-to-end tests in `src/platform/src/Herberger.Platform.ManagementUi/e2e/`.
- **Contracts**: shared contracts in `src/shared/platform-api/*.openapi.yaml`; the
  Platform-internal Management API document in
  `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`.
- **Deployment**: the Compose stamp in `src/platform/deploy/workload/` and the stamp host
  definition in `src/platform/deploy/infrastructure/`.
- **Block actions**: `src/platform/actions/{prepare,build,test,package,deploy}/action.yml`,
  each runnable on its own from the repository root.
- **Persistence** (research R12): Dapper with CQRS. Every command or query class `X.cs` has a
  co-located `X.sql` embedded resource loaded through `SqlResource`. Schema changes are
  FluentMigrator migrations. No Entity Framework in Platform code.
- **Field constraints** come from [data-model.md](data-model.md) and are cited as
  `Entity.field`; they are not repeated here.

**Execution order note**: User Story 5 (Staff job claiming) runs before User Story 4 (analysis
workflow). Both are P2, and the analysis workflow needs the claim, expiry and outcome handling
to finish its jobs.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Repository build configuration, the Platform solution and empty projects, the
shared UX conventions, and the block's `prepare`, `build` and `test` actions.

- [X] T001 Create `global.json` (.NET 10 SDK, `rollForward: latestFeature`), `Directory.Build.props` (nullable enabled, implicit usings, `TreatWarningsAsErrors`, `AnalysisLevel` latest-recommended, `EnforceCodeStyleInBuild`) and `Directory.Packages.props` (central package management enabled) at the repository root (research R15)
- [X] T002 [P] Create `.editorconfig` at the repository root with C# formatting, naming and analyzer severity rules and TypeScript, JSON and YAML indentation rules (research R15, Principle VI)
- [X] T003 Add pinned package versions to `Directory.Packages.props`: Dapper, Npgsql, FluentMigrator.Runner.Postgres, WorkflowCore, WorkflowCore.Persistence.PostgreSQL, AWSSDK.S3, Yarp.ReverseProxy, MailKit, Fluid.Core, Microsoft.Extensions.Identity.Core, Microsoft.AspNetCore.OpenApi, the Aspire hosting, testing and service-defaults packages, xunit.v3, Testcontainers.PostgreSql, Testcontainers, Microsoft.AspNetCore.Mvc.Testing, Microsoft.Extensions.TimeProvider.Testing and a JSON-schema validator for OpenAPI response checks; no Entity Framework package is referenced by Platform code (plan Technical Context)
- [X] T004 Create `src/platform/Herberger.Platform.slnx` and the projects `src/platform/src/Herberger.Platform.{Domain,Processing,Email,Persistence,Storage}/*.csproj` (class libraries), `src/platform/src/Herberger.Platform.Api/Herberger.Platform.Api.csproj` (web), `src/platform/src/Herberger.Platform.AppHost/Herberger.Platform.AppHost.csproj` and `src/platform/src/Herberger.Platform.ServiceDefaults/Herberger.Platform.ServiceDefaults.csproj` (Aspire), with project references following the plan's dependency direction (`Domain` references nothing; only the Platform holds authoritative club data, FR-001)
- [X] T005 [P] Create the xUnit v3 test projects `src/platform/tests/unit/Herberger.Platform.UnitTests/Herberger.Platform.UnitTests.csproj`, `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Herberger.Platform.IntegrationTests.csproj` and `src/platform/tests/contract/Herberger.Platform.ContractTests/Herberger.Platform.ContractTests.csproj`, add them to `src/platform/Herberger.Platform.slnx`, and reference the projects they test (research R15)
- [X] T006 [P] Scaffold the Management Web UI in `src/platform/src/Herberger.Platform.ManagementUi/`: Vite, React, TypeScript (strict), React Router, ESLint, Prettier, Vitest, Testing Library, and Playwright with `@axe-core/playwright`; `package.json` scripts `dev`, `build` (output to `../Herberger.Platform.Api/wwwroot`), `lint`, `typecheck`, `test` and `e2e` (research R14, quickstart §1–2)
- [X] T007 [P] Write `docs/ux-conventions.md`: the domain glossary (club, member, administrator, coach, team, match, video, analysis, job, artifact, Staff Manager) used identically in UI text, contracts and documentation, feedback patterns (pending state within 100 ms, final success or failure), the error-message pattern (what happened, what to do next), confirmation for destructive actions, and the WCAG 2.2 AA rules shared with the Client (research R14, Principle VIII, FR-015)
- [X] T008 [P] Create `src/platform/src/Herberger.Platform.Domain/README.md`, `src/platform/src/Herberger.Platform.Processing/README.md` and `src/platform/src/Herberger.Platform.Email/README.md` (what belongs and what does not, per research R1), and add the three projects to the tables in `src/platform/src/README.md` and `src/platform/README.md`
- [X] T009 [P] Write `src/platform/actions/prepare/action.yml`: install the .NET SDK from `global.json`, Node.js LTS, FFmpeg with `ffprobe`, k6, and the Playwright browsers with their system dependencies; restore `src/platform/Herberger.Platform.slnx`; run `npm ci` in `src/platform/src/Herberger.Platform.ManagementUi` (quickstart Prerequisites, research R15)
- [X] T010 [P] Write `src/platform/actions/build/action.yml`: run `dotnet format src/platform --verify-no-changes`, `dotnet build src/platform -warnaserror`, and the Management Web UI `lint`, `typecheck` and `build` scripts, failing on the first error (quickstart §1, Principle VI)
- [X] T011 [P] Write `src/platform/actions/test/action.yml`: run the unit, integration and contract test projects (integration and contract suites as parallel xUnit collections; the integration suite fails the action when it runs longer than 30 minutes, research R17) and the Management Web UI `test` and `e2e` scripts, failing on the first failed suite (quickstart §2–5, Principle VII); the Compose stamp performance run is added in T127
- [X] T012 Rewrite `src/platform/actions/README.md` and `src/platform/actions/{prepare,build,test,package,deploy}/README.md`: each action is runnable on its own from the repository root, `prepare`, `build` and `test` together run every automated check in quickstart §1–6, any pipeline only invokes these actions, and no pipeline definition outside the block holds Platform-specific toolchain, build or test steps (constitution Development Workflow and Quality Gates)

**Checkpoint**: The empty solution builds with warnings as errors through `src/platform/actions/build`, and `src/platform/actions/test` runs the (empty) suites.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Infrastructure every story needs: Workflow Core compatibility, data access,
migrations, object storage, authentication, authorization, errors, routing, configuration,
the email outbox and contract scaffolding.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T013 Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowCoreCompatibilityTests.cs`: start a trivial Workflow Core workflow with PostgreSQL persistence in its own `wfc` schema on .NET 10, stop the host, start a new host on the same database and verify the workflow resumes. If it cannot pass, stop and record an architecture change under Principle V instead of choosing a replacement (research R7 risk, Principle IV)
- [X] T014 [P] Create the integration test infrastructure in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Infrastructure/`: `PostgresFixture.cs` and `RustFsFixture.cs` (Testcontainers with images pinned by digest, research R18; one fixture instance per xUnit collection so collections run in parallel, research R17; real dependencies rather than mocks, FR-044), `SmtpCaptureServer.cs` (in-process SMTP sink that can also simulate an unreachable relay, a refusal, and a connection dropped after the message was handed over) and `PlatformFactory.cs` (`WebApplicationFactory<Program>` with `FakeTimeProvider`, fixture connection strings and test secrets) (research R15)
- [X] T015 [P] Create domain primitives in `src/platform/src/Herberger.Platform.Domain/Common/`: `Ids.cs` (UUIDv7 for Platform-generated IDs; caller-selected creation IDs are accepted unchanged where the contracts allow them, per data-model.md Conventions), `DomainError.cs` and `Result.cs`; all time comes from an injected `TimeProvider` (data-model.md Conventions)
- [X] T016 [P] Create `src/platform/src/Herberger.Platform.Persistence/Sql/SqlResource.cs` (loads the co-located embedded `.sql` file for a command or query type, cached), an `EmbeddedResource` glob for `**/*.sql` in `src/platform/src/Herberger.Platform.Persistence/Herberger.Platform.Persistence.csproj`, `src/platform/src/Herberger.Platform.Persistence/PersistenceServiceCollectionExtensions.cs` (`NpgsqlDataSource`, transaction helper) and `src/platform/src/Herberger.Platform.Persistence/Paging/KeysetPage.cs` (keyset over `(created_at, id)`, default 50, maximum 100, opaque cursor; FR-021) (research R12)
- [X] T017 Create `src/platform/src/Herberger.Platform.Persistence/Migrations/MigrationRunner.cs`: FluentMigrator runner for the `app` schema with one transaction per migration, plus `GetAppliedVersionAsync` and `LatestVersion` used by readiness (research R8)
- [X] T018 Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210001_Foundation.cs`: the `citext` extension, the `app` schema and the tables for data-model.md Club (Club.id, Club.name, Club.created_at), Member (Member.id, Member.email, Member.display_name, Member.is_administrator, Member.status, Member.password_hash, Member.security_stamp, Member.notification_emails_enabled, Member.access_failed_count, Member.lockout_end, Member.invited_by, Member.invited_at, Member.activated_at, Member.revoked_at, Member.version), Member Token (MemberToken.member_id, MemberToken.purpose, MemberToken.token_hash, MemberToken.expires_at, MemberToken.used_at), Email Delivery (EmailDelivery.template, EmailDelivery.recipient, EmailDelivery.model, EmailDelivery.status, EmailDelivery.attempt_count, EmailDelivery.next_attempt_at, EmailDelivery.sending_until, EmailDelivery.last_error), Email Retry Receipt (EmailRetryReceipt.email_delivery_id, EmailRetryReceipt.operation_id, EmailRetryReceipt.status, EmailRetryReceipt.created_at), Access Denial (AccessDenial.occurred_at, AccessDenial.caller_kind, AccessDenial.caller_id, AccessDenial.operation, AccessDenial.reason) and Data Protection Key (integer identity key, per data-model.md Data Protection Key); the single-club rule of data-model.md Club.id is enforced by the schema (FR-034)
- [X] T019 [P] Create `src/platform/src/Herberger.Platform.Storage/ObjectStore.cs` and `src/platform/src/Herberger.Platform.Storage/StorageServiceCollectionExtensions.cs`: AWSSDK.S3 client (path-style, configured endpoint, credentials from secrets), multipart create, upload-part, complete and abort, 60-second presigned GET used only inside the Platform, delete, and `EnsurePrivateBucketAsync` (research R5, R6, R8, FR-022)
- [X] T020 [P] Create `src/platform/src/Herberger.Platform.Domain/Members/Member.cs` with the state transitions of data-model.md Member.status, the meaning of data-model.md Member.is_administrator, and the last-active-administrator check (FR-012)
- [X] T021 Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210002_Teams.cs` with the tables for data-model.md Team (Team.id, Team.name with a unique index where Team.archived_at is null, Team.archived_at, Team.version) and Team Assignment (TeamAssignment.team_id, TeamAssignment.member_id, TeamAssignment.assigned_at). Teams are foundational because User Stories 2, 3 and 4 all depend on them
- [X] T022 [P] Create `src/platform/src/Herberger.Platform.Domain/Teams/Team.cs` (data-model.md Team.name, Team.archived_at)
- [X] T023 Create the shared team command and query in `src/platform/src/Herberger.Platform.Persistence/Teams/`: `SetTeamCoachesCommand.cs` + `.sql` (accepts any member whose data-model.md Member.status is not `revoked`, administrators included, per data-model.md TeamAssignment.member_id) and `ListTeamsQuery.cs` + `.sql` (all teams for Management endpoints; the calling member's assigned teams where data-model.md Team.archived_at is null on Client endpoints, whatever their Member.is_administrator value; FR-004)
- [X] T024 Create `src/platform/src/Herberger.Platform.Persistence/Members/MemberUserStore.cs` (Dapper implementation of Identity's user, password, email, security-stamp and lockout stores over data-model.md Member.password_hash, Member.security_stamp, Member.access_failed_count and Member.lockout_end; lockout state is persisted, so a restart doesn't reset it, research R18) and `src/platform/src/Herberger.Platform.Persistence/Members/GetMemberForAuthQuery.cs` + `.sql`; never use Entity Framework stores (research R2)
- [X] T025 Create `src/platform/src/Herberger.Platform.Persistence/DataProtection/PostgresXmlRepository.cs` (`IXmlRepository` over the data-model.md Data Protection Key table) (research R2)
- [X] T026 Create authentication in `src/platform/src/Herberger.Platform.Api/Authentication/`: `ManagementCookieSetup.cs` (HttpOnly, Secure, SameSite=Strict, antiforgery header `X-XSRF-TOKEN`), `ClientBearerSetup.cs` (one-hour access tokens) and `MemberValidationHandler.cs`, which on every request reloads the member and rejects it when data-model.md Member.status is not `active` or data-model.md Member.security_stamp changed (FR-002, FR-008, research R2)
- [X] T027 Create authorization in `src/platform/src/Herberger.Platform.Domain/Authorization/AccessPolicy.cs` (the data-model.md Authorization Rules table; administrator access grants nothing extra on Client endpoints) and `src/platform/src/Herberger.Platform.Api/Authorization/Policies.cs` (Administrator, Coach, StaffManager and JobCredential policies, checked before any data is read; resource checks return 404 when revealing existence would leak data, 403 otherwise); each rule has exactly one live implementation, with no unused parallel code (FR-003, FR-004, FR-005, research R18)
- [X] T028 [P] Create `src/platform/src/Herberger.Platform.Api/Problems/ProblemTypes.cs` and `src/platform/src/Herberger.Platform.Api/Problems/ProblemMapping.cs`: RFC 9457 documents with every slug and status in contracts/http-conventions.md Errors (including `precondition-failed`, `unsupported-media-type` for a non-JSON body, and `range-not-satisfiable`); validation problems carry an `errors` map per field; every title and detail states what happened and what the caller can do next; `traceId` included; no stack traces, SQL, internal identifiers, object keys, storage URLs, SDK request IDs or raw tool output; HEAD responses never carry a body (FR-017, research R13, R18)
- [X] T029 Create `src/platform/src/Herberger.Platform.Api/Authorization/DenialResultHandler.cs` and `src/platform/src/Herberger.Platform.Api/Authorization/AccessDenialRecorder.cs` with `src/platform/src/Herberger.Platform.Persistence/AccessDenials/RecordAccessDenialCommand.cs` + `.sql`: every authorization-caused 401, 403 and 404 returns a standard denial whose detail gives a next step without revealing whether the resource exists (FR-005, FR-017), and is recorded with data-model.md AccessDenial.caller_kind, AccessDenial.caller_id, AccessDenial.operation (route template only) and AccessDenial.reason; a transient failure to record a denial is retried rather than dropped (research R18); add `src/platform/src/Herberger.Platform.Persistence/AccessDenials/PurgeAccessDenialsCommand.cs` + `.sql`, run daily by a hosted service, which removes only entries whose data-model.md AccessDenial.occurred_at is older than 90 days, so denials survive restarts
- [X] T030 [P] Create `src/platform/src/Herberger.Platform.Api/Routing/ApiRoutes.cs`: route groups `/api/management/v1`, `/api/client/v1`, `/api/staff/v1/manager` and `/api/staff/v1/job`; an unknown version, including on fallback routes, returns `400 unsupported-version` listing the supported versions (FR-007, research R18); an unknown route returns a 404 problem with a next step (FR-017); a credential type used on the wrong prefix returns 401; a JSON operation called without `Content-Type: application/json` returns `415 unsupported-media-type` (contracts/http-conventions.md)
- [X] T031 [P] Create `src/platform/src/Herberger.Platform.Api/Http/Paging.cs` (`limit` and `cursor` binding, `{ items, nextCursor }`, never an unbounded list) and `src/platform/src/Herberger.Platform.Api/Http/ETags.cs` (ETag from `version`, missing `If-Match` → 428, stale → 409, and the documented exceptions in contracts/http-conventions.md Concurrency: a member's own notification setting, sign-out and logout; research R17) (FR-021)
- [X] T032 Create the email outbox: `src/platform/src/Herberger.Platform.Email/Outbox/EmailOutbox.cs` (enqueue inside the caller's transaction), `src/platform/src/Herberger.Platform.Persistence/Email/{EnqueueEmailCommand,ClaimDueEmailsQuery,MarkEmailSendingCommand,MarkEmailSentCommand,MarkEmailAttemptFailedCommand,FailUncertainEmailsCommand}.cs` + `.sql`, `src/platform/src/Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` (hosted service; MailKit over the operator-configured relay only; commits `sending` with a lease in data-model.md EmailDelivery.sending_until before contacting the relay; at most 3 automatic attempts in total per data-model.md EmailDelivery.attempt_count: the first send, then retries after 1 and 5 minutes via EmailDelivery.next_attempt_at; a refusal is retried and the third ends `failed`; an uncertain acceptance (connection dropped after the message was handed over, or an expired lease found while `sending`) ends `failed` with EmailDelivery.last_error "Delivery uncertain" and is never resent automatically, research R17; follows the transitions of data-model.md EmailDelivery.status; removes single-use tokens from data-model.md EmailDelivery.model after sending; sends only the templates of data-model.md EmailDelivery.template to data-model.md EmailDelivery.recipient) and `src/platform/src/Herberger.Platform.Email/Templates/TemplateRenderer.cs` (Fluid, embedded HTML and text templates, HTML-encoded values, no user-supplied HTML) (FR-038, research R11)
- [X] T033 [P] Create `src/platform/src/Herberger.Platform.Api/Configuration/HerbergerOptions.cs` and `src/platform/src/Herberger.Platform.Api/Configuration/SecretsConfiguration.cs`: key-per-file provider for `/run/secrets`, options for Club, PublicBaseUrl, Database, ObjectStore, Smtp, Media, Jobs and ReverseProxy (including `TrustedPeer`) from contracts/operations.md Configuration, `ValidateOnStart`; `PublicBaseUrl` must be an absolute HTTPS origin at the root (a port and one trailing slash allowed; no path, credentials, query or fragment); a blank SMTP username disables relay authentication and a nonblank one requires a readable `smtp_password` secret; every startup error names the setting or secret but never its value; logs and traces redact secrets and credentials, including invitation and recovery tokens in request paths (FR-037, research R9, R18)
- [X] T034 Create `src/platform/src/Herberger.Platform.ServiceDefaults/Extensions.cs` (OpenTelemetry logs, metrics and traces with W3C Trace Context; structured JSON logs on standard output, and OTLP export only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, research R13, contracts/operations.md; `/health/live`) and the composition root `src/platform/src/Herberger.Platform.Api/Program.cs` wiring the Foundational services and serving the built Management Web UI from `wwwroot` with cache-busting file names, so production needs no separate UI container (FR-014)
- [X] T035 [P] Create `src/shared/platform-api/client.v1.openapi.yaml` and `src/shared/platform-api/staff.v1.openapi.yaml` with info, versioned servers, security schemes and the shared components (Problem, page wrapper, upload-session schemas) from contracts/http-conventions.md, documented where they are defined, and list both files in `src/shared/platform-api/README.md` (FR-006, FR-007, research R4)
- [X] T036 [P] Create `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` with info, the `/api/management/v1` server, the cookie security scheme and the shared components from contracts/http-conventions.md (contracts/management-api.md, research R4)
- [X] T037 Create `src/platform/tests/contract/Herberger.Platform.ContractTests/Infrastructure/OpenApiDriftTests.cs` (the generated OpenAPI document for each prefix equals its committed file: `/api/client/v1` and `/api/staff/v1` against `src/shared/platform-api`, `/api/management/v1` against `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`) and `src/platform/tests/contract/Herberger.Platform.ContractTests/Infrastructure/ResponseSchemaValidator.cs` (used by later contract and integration tests to validate real responses against the committed schemas) (FR-041, SC-009)
- [X] T038 [P] Write unit tests in `src/platform/tests/unit/Herberger.Platform.UnitTests/Http/`: `PagingTests.cs` (default 50, maximum 100, cursor round trip), `ETagsTests.cs` (428, 409 and the documented exceptions), `ProblemMappingTests.cs` (every slug in contracts/http-conventions.md; no internal details; every detail has a next step; validation `errors` map) and `ApiRoutesTests.cs` (`unsupported-version` with the supported versions, unknown route, `415` for a non-JSON body)
- [X] T039 [P] Write integration tests `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Email/EmailOutboxTests.cs` (a rolled-back transaction sends nothing; with the relay refusing, the triggering action still succeeds and the delivery ends `failed` after 3 attempts in total, at 0, 1 and 5 minutes on the fake clock; a connection dropped after the message was handed over, and a Platform stop while `sending` followed by a restart, each end `failed` as "Delivery uncertain" with exactly one message at the relay; tokens are removed after sending; research R17) and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Authorization/AccessDenialRecordingTests.cs` (denials are recorded with the route template only, survive a restart, are recorded after a transient write failure, and are purged after 90 days on the fake clock) (FR-005, FR-044)

**Checkpoint**: The foundation is ready and its tests pass. User story work can begin.

---

## Phase 3: User Story 1 - Operator Brings a Club Stamp Online Safely (Priority: P1) 🎯 MVP

**Goal**: One Docker Compose stamp per club, where a one-shot `initialize` step (migrations,
private bucket, club and first administrator) must succeed before the Platform reports ready,
with secrets supplied only at runtime.

**Independent Test**: Start a fresh stamp and check readiness; repeat with a failing migration,
an older schema and a missing secret (quickstart §2 initialization and readiness scenarios,
quickstart §5 `ComposeStampSmokeTests`).

### Tests for User Story 1 ⚠️

> Write these tests first and confirm that they fail before implementation.

- [X] T040 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/InitializationTests.cs`: a fresh database is fully migrated, the bucket denies public access, and exactly one first-administrator invitation is queued; a second run changes nothing and exits 0 (User Story 1 scenarios 1 and 4, FR-035, FR-036)
- [X] T041 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/ReadinessTests.cs` covering every row of contracts/operations.md Readiness: a failing migration, an older schema version, an unfinished or failed bootstrap and an unreadable startup marker each keep `/health/ready` at 503 with an `application/json` report (not a problem document) holding the matching `status` and `check`; ordinary API, Web UI and Staff requests get `503 not-ready` with `Retry-After` (HEAD without a body), including after an unreadable marker once ready; after the gate has opened, a PostgreSQL or object-store outage gives affected operations a retryable `503 dependency-unavailable` problem (User Story 1 scenarios 2 and 5, FR-035, FR-039, FR-043, SC-001)
- [X] T042 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/SecretsTests.cs`: a missing or unreadable secret, and a missing or invalid `PublicBaseUrl` (a path, query, fragment, credentials or plain HTTP), stop `initialize` and the Platform with a message naming the secret or setting; `smtp_password` is required only with a nonblank SMTP username; readiness is never reported; captured logs never contain secret values or invitation and recovery tokens; without `OTEL_EXPORTER_OTLP_ENDPOINT` the Platform and `initialize` write structured JSON log entries to standard output and attempt no OTLP export, and with it set they export logs, metrics and traces to that endpoint (User Story 1 scenario 3, FR-037, FR-043, research R13, R18, contracts/operations.md)
- [X] T043 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs`: start `src/platform/deploy/workload/compose.yaml` with test secrets and a test operator environment, and verify that a successful `initialize` for the current startup precedes a healthy `platform`, including after Docker restarts only `platform` (a prior startup's result never makes it ready); that `postgres` and `rustfs` publish no host ports; that no service beyond the four documented ones exists; and that with a nonblank SMTP username and `compose.smtp-auth.yaml`, a missing `smtp_password` fails the start with a message naming it; remove the stamp afterwards (quickstart §5, contracts/operations.md, FR-034, FR-035, SC-001)

### Implementation for User Story 1

- [X] T044 [P] [US1] Create `src/platform/src/Herberger.Platform.Persistence/Club/EnsureClubCommand.cs` + `.sql` (creates the single row only if absent, per data-model.md Club.id and Club.name) and `src/platform/src/Herberger.Platform.Persistence/Members/CreateFirstAdministratorInvitationCommand.cs` + `.sql` (an invited administrator with a Platform-generated data-model.md Member.id, per Member.is_administrator, Member.status, Member.invited_at and Member.security_stamp, an invitation token per data-model.md MemberToken.purpose and MemberToken.expires_at, and a queued invitation email, all in one transaction; a no-op when an invited or active administrator already exists, per data-model.md Member Rules, FR-036)
- [X] T045 [P] [US1] Create `src/platform/src/Herberger.Platform.Api/Authentication/MemberTokenService.cs`: 256-bit tokens stored only as a SHA-256 hash per data-model.md MemberToken.token_hash, invitation and recovery expiry per data-model.md MemberToken.expires_at, single use per data-model.md MemberToken.used_at, and the token kind per data-model.md MemberToken.purpose and MemberToken.member_id (research R2)
- [X] T046 [P] [US1] Create `src/platform/src/Herberger.Platform.Email/Templates/invitation.html.liquid` and `src/platform/src/Herberger.Platform.Email/Templates/invitation.txt.liquid` (link built from `PublicBaseUrl`; always sent, never filtered by notification settings) (FR-038)
- [X] T047 [US1] Create `src/platform/src/Herberger.Platform.Api/Initialization/InitializeCommand.cs` and run it from `src/platform/src/Herberger.Platform.Api/Program.cs` when started with `initialize`, following the steps in contracts/operations.md `initialize` command; report the failed step on a nonzero exit; the `init` supervisor writes the data-model.md Startup Marker (StartupMarker.startup_id, StartupMarker.state, StartupMarker.failed_step, StartupMarker.written_at) only after it confirms the process exit, so only a successful exit for the current startup can open readiness (FR-035, FR-036, research R8, R18)
- [X] T048 [US1] Create `src/platform/src/Herberger.Platform.Api/Readiness/ReadinessGate.cs` and `src/platform/src/Herberger.Platform.Api/Readiness/ReadinessMiddleware.cs` implementing contracts/operations.md Readiness: the JSON report with `status` and `check` from data-model.md StartupMarker.state for the current StartupMarker.startup_id (a missing, `running` or other-startup marker gives `initializing` and an unreadable or malformed one gives `dependency-unavailable`, both with `check: bootstrap`), the applied migration version against `MigrationRunner.LatestVersion` and the PostgreSQL and object-store probes; `503 not-ready` with `Retry-After` for ordinary requests while gated (bodyless for HEAD); an unreadable marker closes the gate again; once open, dependency outages surface as retryable `503 dependency-unavailable` problems from the affected operations, never recording media as stored when it is not (FR-035, FR-039, research R8)
- [X] T049 [US1] Create `src/platform/src/Herberger.Platform.Api/Hosting/TlsAndForwardedHeaders.cs`: direct mode terminates TLS in Kestrel from the `tls_certificate` and `tls_certificate_password` secrets; trusted reverse-proxy mode accepts forwarded headers only from `Herberger__ReverseProxy__TrustedPeer`, rejects ordinary requests without an effective HTTPS scheme, and serves `/health/live` and `/health/ready` on the cleartext listener; plain HTTP never serves API or UI traffic outside development (FR-002, research R9, contracts/http-conventions.md Transport)
- [X] T050 [US1] Create `src/platform/src/Herberger.Platform.Api/Dockerfile`: multi-stage build (Node builds the Management Web UI into `wwwroot`, .NET publishes the Api), Linux runtime image with `ffmpeg` and `ffprobe`, non-root user; the default command serves and `initialize` runs initialization (research R1, R10, FR-014)
- [X] T051 [US1] Write `src/platform/deploy/workload/compose.yaml`: services `platform`, `init` (same image) and `postgres` and `rustfs`; `platform` starts once PostgreSQL and RustFS are healthy, and `init` runs a separate one-shot `initialize` process for each new Platform startup, including Docker's automatic restarts, and writes the data-model.md Startup Marker to a volume shared with `platform` (contracts/operations.md Services); key-per-file secrets from contracts/operations.md mounted under `/run/secrets`; the operator's settings from contracts/operations.md Configuration, including the optional `OTEL_EXPORTER_OTLP_ENDPOINT` (research R13), passed to both `platform` and `init`; a readiness health check over HTTPS in direct mode; an internal network with no host ports for `postgres` and `rustfs`; no UI container, workflow server, broker or cache (FR-014, FR-034, FR-035, FR-037)
- [X] T052 [P] [US1] Write `src/platform/deploy/workload/compose.caddy.yaml` with `src/platform/deploy/workload/Caddyfile` (optional automatic HTTPS for `HERBERGER_PUBLIC_HOST`, forwarding over HTTP to `platform:8080` in trusted reverse-proxy mode, `platform` publishing no port), `src/platform/deploy/workload/compose.reverse-proxy.yaml` (the operator's own proxy in trusted reverse-proxy mode, with `TrustedPeer` set and the readiness check over HTTP) and `src/platform/deploy/workload/compose.smtp-auth.yaml` (mounts `smtp_password` for an authenticated relay, applied after the base file and any proxy override), per contracts/operations.md and research R9 (FR-002)
- [X] T053 [P] [US1] Update `src/platform/deploy/infrastructure/stamp.bicep`, `src/platform/deploy/infrastructure/cloud-init.yaml` and `src/platform/deploy/infrastructure/README.md` so the provisioned host runs `src/platform/deploy/workload/compose.yaml` unchanged, writes secrets only as key-per-file files at runtime, exposes only the Platform's HTTPS port, and claims no host operating system, CPU architecture or GPU support (FR-034, FR-037, FR-045)
- [X] T054 [US1] Rewrite `src/platform/deploy/README.md` and `src/platform/deploy/workload/README.md` with the operator steps from a clean machine to `/health/ready` reporting `ready` (the steps the SC-002 release acceptance check follows), the secrets and configuration tables from contracts/operations.md, the order of the `-f` overrides (base, proxy, SMTP authentication), and update `src/platform/deploy/workload/operator.env.example` with placeholder values only; state that no host operating system or CPU architecture is claimed as supported (FR-037, FR-045)

**Checkpoint**: A stamp initializes and reports ready only after success, and the US1 tests pass. This is the MVP.

---

## Phase 4: User Story 2 - Administrator Manages the Club (Priority: P1)

**Goal**: Administrators manage members, administrator access, teams and coach assignments,
email delivery failures, access denials and their own notification setting in the accessible,
responsive Management Web UI, which offers no coaching features.

**Independent Test**: Sign in as an administrator, invite a member, create a team and assign
the member, then revoke the member and confirm they are rejected (quickstart §2 last-administrator,
Management API schema and e2e scenarios; quickstart §6 Playwright timings).

### Tests for User Story 2 ⚠️

> Write these tests first and confirm that they fail before implementation.

- [X] T055 [P] [US2] Write `src/platform/tests/unit/Herberger.Platform.UnitTests/Domain/MemberTests.cs`: every allowed and forbidden status transition, security-stamp rotation on administrator-access change, password change and revocation, and the last-administrator rule (FR-012)
- [X] T056 [P] [US2] First add the auth (sign-in, sign-out with the named antiforgery header, invitation activation, recovery) and members paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MembersEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` through `ResponseSchemaValidator`; inviting with a `creationId` uses it as data-model.md Member.id, a duplicate ID returns 409 without changing the existing member, and `GET /members/{id}` returns revoked members with their `ETag`; `GET /members?eligibleForCoaching=true` omits revoked members; activation creates an account with exactly the requested administrator access; revocation rejects the member's next request with no club data; a member without administrator access gets 403 naming an administrator to contact; concurrent demotions or revocations never remove the last active administrator (`409 last-administrator`); sign-out returns 204 with or without a session and without an antiforgery header (research R17); recovery always returns 202, and a rejected invitation or recovery link is recorded as an Access Denial (research R18); an administrator assigned to one team reaches exactly that team on Client endpoints (User Story 2 scenarios 1, 3, 4 and 8, FR-004, FR-008, FR-012)
- [X] T057 [P] [US2] First add the teams and coach-assignment paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/TeamsEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` through `ResponseSchemaValidator`; create (with `creationId`, duplicate → 409), rename and archive; `GET /teams/{id}` returns archived teams with their `ETag`; duplicate active names are rejected; coach assignments are paged by `GET /teams/{id}/coaches` and omit revoked members; `PUT /teams/{id}/coaches` replaces atomically, accepts any member who isn't revoked, administrators included, and returns 400 above 500 entries and 413 above 32 KiB without changing the roster or its version; changes are visible on the coach's next Client request; `If-Match` is enforced (User Story 2 scenario 2, FR-009, contracts/management-api.md)
- [X] T058 [P] [US2] First add the email-delivery, access-denial and me paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/EmailAndAuditEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` through `ResponseSchemaValidator`; failed deliveries, including "Delivery uncertain", are listed and `GET /email-deliveries?deliveryId=` reads one; a retry with an `operationId` returns 202 with a receipt `Location`, a resubmission returns the same receipt without queuing again, an unknown delivery returns 404 and a delivery that isn't failed returns 409; the receipt read reports `queued`, `sent` or `failed`; access denials are listed; the administrator turns notification emails off and on without `If-Match` (FR-005, FR-011, FR-038b, contracts/management-api.md Email, research R17)
- [X] T059 [P] [US2] Write Playwright tests `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts`, with `src/platform/src/Herberger.Platform.ManagementUi/e2e/global-setup.ts` (starts PostgreSQL and RustFS with Testcontainers, runs the Platform's `initialize` step, starts the Platform serving the built UI with a controllable clock, and seeds an administrator session and a coach deterministically) and `src/platform/src/Herberger.Platform.ManagementUi/e2e/global-teardown.ts`: a keyboard-only test of every administrative task in the default suite, without retries or quarantine (sign in and sign out; invite a member, change their administrator access, reinvite and revoke them; create, rename and archive a team and assign its coaches; register and revoke a Staff Manager; follow analyses; delete a video or artifact and follow its cleanup; retry a failed email; read access denials; and change notification settings; contracts/management-api.md); axe reports no WCAG 2.2 AA violations on every page; the R18 accessibility rules hold (reflow at 320 CSS pixels, 24×24 pixel targets, visible label in the accessible name, first keyboard stop on the main heading on direct entry, assertive failure announcements, confirm buttons naming the action, empty-list guidance, a way back from unknown routes); a lost creation response is reconciled by reading the exact ID and never resubmitted automatically; domain terms match `docs/ux-conventions.md`; no match preparation, video review or presentation screens exist; a coach sees the no-permission page naming a contact (User Story 2 scenarios 4, 6 and 7, FR-013, FR-015, SC-007, research R18)
- [X] T060 [P] [US2] Write Playwright timing tests `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` that measure, for representative Management actions (sign in, the session check on entry, invite, assign coaches, paged list reads and filters, revoke, archive), that visible acknowledgement appears within 100 ms and that 95% of actions show their final result within 1 s, failing the run when missed (User Story 2 scenario 5, FR-016, SC-006, quickstart §6)

### Implementation for User Story 2

- [X] T061 [P] [US2] Extend `src/platform/src/Herberger.Platform.Domain/Members/Member.cs` with invite, activate, grant or remove administrator access, change password, revoke and reinvite operations (data-model.md Member.status, Member.is_administrator, Member.security_stamp, Member.password_hash)
- [X] T062 [US2] Create member commands and queries in `src/platform/src/Herberger.Platform.Persistence/Members/`: `InviteMemberCommand` (uses a supplied `creationId` as data-model.md Member.id and rejects a duplicate without changing the existing member), `ActivateMemberCommand`, `SetAdministratorAccessCommand`, `RevokeMemberCommand`, `ReinviteMemberCommand`, `GetMemberQuery` (by ID, revoked members included), `ListMembersQuery` (optional eligible-for-coaching filter) and `SetNotificationSettingCommand` (no version check, research R17) (each `.cs` + `.sql`); administrator-access and revocation changes take a transaction-scoped advisory lock and count active administrators in the same transaction, per data-model.md Member Rules (FR-012); fields per data-model.md Member.email, Member.display_name, Member.notification_emails_enabled, Member.version, Member.invited_by, Member.invited_at, Member.activated_at and Member.revoked_at; revocation also revokes the member's refresh tokens once that table exists (FR-008)
- [X] T063 [P] [US2] Create the administrator team commands and queries in `src/platform/src/Herberger.Platform.Persistence/Teams/`: `CreateTeamCommand` (uses a supplied `creationId` as data-model.md Team.id; duplicate rejected without change), `RenameTeamCommand`, `ArchiveTeamCommand`, `GetTeamQuery` (by ID, archived teams included) and `ListTeamCoachesQuery` (paged, omits revoked members) (each `.cs` + `.sql`; data-model.md Team.name, Team.archived_at, Team.version), building on the team tables and shared queries from the Foundational phase (FR-009)
- [X] T064 [P] [US2] Create `src/platform/src/Herberger.Platform.Email/Templates/recovery.html.liquid` and `src/platform/src/Herberger.Platform.Email/Templates/recovery.txt.liquid` (always sent, never filtered by notification settings) (FR-038)
- [X] T065 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/AuthEndpoints.cs`: sign-in, sign-out (clears the cookie with or without a session and needs no antiforgery header; always 204, research R17), invitation activation, recovery request (always 202) and recovery reset per contracts/management-api.md, using `MemberTokenService` and Identity lockout; a rejected invitation or recovery link is recorded as an Access Denial (research R18); matching the paths committed in T056
- [X] T066 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/MembersEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Management/TeamsEndpoints.cs` per contracts/management-api.md Administration: paging, by-ID reads returning the current `ETag`, `creationId` with the creation `Location`, `eligibleForCoaching`, `If-Match`, the `last-administrator` problem, invitation email queued in the same transaction, paged coach assignments and atomic roster replacement through `SetTeamCoachesCommand` with the 500-entry (400) and 32 KiB (413) limits; matching the paths committed in T056 and T057 (FR-008, FR-009, FR-012)
- [X] T067 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/EmailDeliveriesEndpoints.cs` (list failed, read by `deliveryId`, retry with an optional `operationId` receipt, receipt read), `src/platform/src/Herberger.Platform.Api/Management/AccessDenialsEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Management/MeEndpoints.cs` (`GET /me`, `PATCH /me/notification-settings` without `If-Match`, research R17), with `src/platform/src/Herberger.Platform.Persistence/Email/{ListEmailDeliveriesQuery,RetryEmailDeliveryCommand,GetEmailRetryReceiptQuery}.cs` + `.sql` (data-model.md EmailDelivery.status `failed → queued`, EmailDelivery.last_error shown; receipts per data-model.md EmailRetryReceipt.operation_id and EmailRetryReceipt.status, a delivery being sent reported as `queued`) and `src/platform/src/Herberger.Platform.Persistence/AccessDenials/ListAccessDenialsQuery.cs` + `.sql`; matching the paths committed in T058 (FR-005, FR-011, FR-038a, FR-038b)
- [X] T068 [US2] Create the UI foundation in `src/platform/src/Herberger.Platform.ManagementUi/src/`, following `docs/ux-conventions.md` and research R18: `api/client.ts` (fetch with cookie, `X-XSRF-TOKEN`, problem-document parsing with per-field `errors`, ETag handling, fresh creation IDs, reconciliation of a lost response by reading the exact record by ID and never replaying a submission); `operations/` (every submission, including forms, dialogs, editors, list filters, paged reads and a retried first page during live updates, shows pending feedback within 100 ms and always reaches a final result, also for an earlier draft the user replaced; live lists recover after an interrupted page load and reload explicitly after an operation); `components/` (pending indicator, final-state notice announced assertively on failure, confirmation dialog whose confirm button names the action, accessible form fields showing each error at its field, paged data table with empty-state guidance, focus moved to the result when a status check replaces its control); `routes.tsx` with an unknown-route page offering a way back; and an app shell with a skip link, the first keyboard stop on the page's main heading on direct entry, reflow at 320 CSS pixels and 24×24 pixel targets (FR-013, FR-015, FR-016, FR-017)
- [X] T069 [US2] Create the pages `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{SignIn,ActivateInvitation,Recovery,NoPermission}.tsx`; `NoPermission` tells a member without administrator access that they lack permission and names an administrator to contact, without disclosing whether a resource exists (User Story 2 scenario 4, research R18)
- [X] T070 [US2] Create the pages `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Members,Teams,EmailDeliveries,AccessDenials,Settings}.tsx` with component tests in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/`: removing administrator access asks for confirmation; the team coach editor pages eligible members and shows the roster limits; failed deliveries show "Delivery uncertain" distinctly and a retry is tracked through its receipt (FR-008, FR-009, FR-011, FR-038b, research R17, R18)

**Checkpoint**: Club administration works on its own through the Management Web UI, and the US2 tests, including the axe and timing e2e tests, pass.

---

## Phase 5: User Story 3 - Coach Works With Teams, Matches and Video (Priority: P1)

**Goal**: Coaches use the Client contract to sign in, read their teams, manage matches, upload
video resumably and stream accepted video; the Platform inspects and prepares each upload and
administrators can delete media.

**Independent Test**: Using only `client.v1.openapi.yaml`, list teams, create a match, upload
and stream a video, then try the same on another team (quickstart §2 access-denial, upload,
inspection and range-read scenarios).

### Tests for User Story 3 ⚠️

> Write these tests first and confirm that they fail before implementation.

- [X] T071 [P] [US3] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientAuthContractTests.cs`: responses validate against `client.v1.openapi.yaml` through `ResponseSchemaValidator`; token, refresh (each refresh token works once and rotates; reusing a rotated token revokes all of the member's refresh tokens) and logout (`{ refreshToken }` without a bearer token, also after the access token expired; always 204, research R17); a revoked member gets 401; `GET /me` and `PATCH /me/notification-settings` without `If-Match` (FR-038b, research R2)
- [X] T072 [P] [US3] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientTeamsMatchesContractTests.cs` and `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientVideosContractTests.cs`: responses validate against `client.v1.openapi.yaml`; lists are paged with at most 100 items; match archive requires `If-Match` and a repeat on an archived match returns 204 (research R17); `HEAD /videos/{id}/playback` has the same access rules and headers as GET; a non-JSON body returns 415; an administrator who isn't assigned to the team, a coach of another team, a revoked coach and an anonymous caller each get the documented denial on every endpoint, with no data or confirmation of existence, and each denial is recorded as an Access Denial (User Story 3 scenarios 1, 5 and 6, FR-004, FR-041, FR-042, SC-003)
- [X] T073 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs`: an interrupted upload resumes, a re-sent part replaces the old one, completion yields exactly one `pending` video and a repeat returns the same video ID and receipt; when an interrupted part replacement left storage out of sync, completion returns 409 naming the parts to resend and publishes nothing; sessions inactive for 24 hours are aborted (advance `FakeTimeProvider`); oversized uploads get 413; Platform memory stays flat while parts stream (research R18); with the object store stopped during completion, the upload returns a retryable 503 and no video row is created; problem details for a missing or already completed upload give a next step (FR-017, FR-019, edge cases)
- [X] T074 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs`: generate small clips with FFmpeg at test time; H.264 in MKV is accepted with a fast-start MP4 rendition and recorded properties; an unsupported codec or a clip beyond the media limits is rejected with a reason and next step; no more than 2 FFmpeg or `ffprobe` processes run at once (User Story 3 scenarios 2 and 3, FR-024, FR-025)
- [X] T075 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaReadTests.cs` covering contracts/http-conventions.md Media reads: `Range: bytes=1000000-` returns 206 and streams; `HEAD` returns the same status and headers as GET without a body; `If-Range` mismatch returns the full response; `If-None-Match` gives a bodyless 304, an unmet `If-Match` 412 and an unsatisfiable range 416 with `Content-Range: bytes */length`; an unavailable object returns 503 with `Retry-After`; errors are Platform-authored problems with no storage location or error body; a cancelled read stops the upstream request; Platform memory stays flat while reading a 2 GiB object (User Story 3 scenario 4, FR-022, FR-023)
- [X] T076 [P] [US3] First add the media paths (`GET /videos`, `DELETE /videos/{id}`, `DELETE /artifacts/{id}`, `GET /media-deletions/{id}`) to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MediaDeletionTests.cs`: responses validate against `management.v1.openapi.yaml`; an administrator deletes a video with `If-Match`, coaches stop seeing it immediately, and the response is 202 with a `Location`; `GET /media-deletions/{id}` reports `totalObjects`, `remainingObjects` and `discovering`, `retrying` after an injected storage error, and `completed` only once every stored object, including the playback rendition and any job logs, is confirmed removed, and the attempts' history is gone; `GET /videos?videoId=` reads one video; archiving a match or team hides its media without deleting it; revoking a member deletes no media (FR-026, research R18)

### Implementation for User Story 3

- [X] T077 [US3] Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210003_MatchesMedia.cs` with the tables for data-model.md Match (Match.id, Match.team_id, Match.title, Match.kickoff_at, Match.notes, Match.archived_at, Match.version), Upload Session (UploadSession.purpose, UploadSession.owner_member_id and UploadSession.owner_job_attempt_id with a check that exactly one is set, created without a foreign key because the Job Attempt table arrives in T095, UploadSession.target_key, UploadSession.s3_upload_id, UploadSession.declared_size, UploadSession.parts as the `upload_part` child table with its composite key, UploadSession.status, UploadSession.last_activity_at), Video (Video.match_id, Video.uploaded_by, Video.original_file_name, Video.source_key, Video.playback_key, Video.inspection_state, Video.rejection_reason, Video.container, Video.video_codec, Video.audio_codec, Video.duration_ms, Video.width, Video.height, Video.frame_rate, Video.size_bytes, Video.deleted_at), Member Refresh Token (MemberRefreshToken.member_id, MemberRefreshToken.token_hash, MemberRefreshToken.expires_at, MemberRefreshToken.revoked_at, MemberRefreshToken.replaced_by) and Media Deletion (MediaDeletion.id, MediaDeletion.video_id, MediaDeletion.artifact_id created without a foreign key because the Artifact table arrives in T095, MediaDeletion.requested_by, MediaDeletion.requested_at, MediaDeletion.status, MediaDeletion.discovering, MediaDeletion.total_objects, MediaDeletion.remaining_objects, MediaDeletion.objects as the `media_deletion_object` child table, MediaDeletion.completed_at)
- [X] T078 [P] [US3] Create `src/platform/src/Herberger.Platform.Domain/Matches/Match.cs` (data-model.md Match.title, Match.notes stored and returned as plain text, Match.kickoff_at, Match.archived_at, Match.team_id) and `src/platform/src/Herberger.Platform.Domain/Media/Video.cs` with the transitions of data-model.md Video.inspection_state and the rule of data-model.md Video.rejection_reason
- [X] T079 [US3] Create Client authentication in `src/platform/src/Herberger.Platform.Api/Client/AuthEndpoints.cs` and `src/platform/src/Herberger.Platform.Persistence/Members/RefreshTokens/{IssueRefreshTokenCommand,RotateRefreshTokenCommand,RevokeRefreshTokenCommand}.cs` + `.sql`: token, refresh and logout per contracts/client-api.md Session, with refresh tokens per data-model.md MemberRefreshToken.token_hash, MemberRefreshToken.expires_at, MemberRefreshToken.revoked_at and MemberRefreshToken.replaced_by (reuse of a rotated token revokes every token of data-model.md MemberRefreshToken.member_id); logout takes the refresh token alone and always returns 204 (research R17); revoked members get 401; plus `GET /me` and `PATCH /me/notification-settings` without `If-Match` (FR-002, FR-038b)
- [X] T080 [P] [US3] Create match and video commands and queries in `src/platform/src/Herberger.Platform.Persistence/Matches/` (`ListTeamMatchesQuery`, `GetMatchQuery`, `CreateMatchCommand`, `UpdateMatchCommand`, `ArchiveMatchCommand` with a version check that returns success without one when the match is already archived, research R17) and `src/platform/src/Herberger.Platform.Persistence/Videos/` (`ListMatchVideosQuery`, `GetVideoQuery`, `CreateVideoCommand`, `RecordInspectionCommand`, `DeleteVideoCommand`) (each `.cs` + `.sql`; keyset pages; coach queries filter on team assignment and on data-model.md Team.archived_at, Match.archived_at and Video.deleted_at; `RecordInspectionCommand` writes data-model.md Video.container, Video.video_codec, Video.audio_codec, Video.duration_ms, Video.width, Video.height, Video.frame_rate and Video.size_bytes; optimistic concurrency on data-model.md Match.version) (FR-018, FR-021)
- [X] T081 [US3] Create `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` and the commands and queries in `src/platform/src/Herberger.Platform.Persistence/Uploads/` (each `.cs` + `.sql`) per contracts/http-conventions.md Upload sessions: create (part size 8–64 MiB, at most 10,000 parts, size limit per data-model.md UploadSession.declared_size), stream each part straight into an S3 multipart part without buffering it (data-model.md UploadSession.parts, UploadSession.s3_upload_id, UploadSession.target_key never returned), list received parts, complete idempotently (Client: `202` video receipt; Staff: `200` upload receipt that publishes nothing; `409` naming the parts to resend when storage is out of sync with the recorded parts), abort (data-model.md UploadSession.status); the owner is a member or a job attempt (data-model.md UploadSession.owner_member_id, UploadSession.owner_job_attempt_id) and the session kind is data-model.md UploadSession.purpose; storage and SDK failures are reported without keys or request IDs (research R18); add `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs` (hosted service aborting sessions whose data-model.md UploadSession.last_activity_at is 24 hours old and confirming the multipart abort) (research R5, FR-019)
- [X] T082 [US3] Create `src/platform/src/Herberger.Platform.Api/Media/MediaReadForwarder.cs` implementing contracts/http-conventions.md Media reads for GET and HEAD: authorize, presign a 60-second GET, forward with YARP `IHttpForwarder` passing `Range`, `If-Range` and conditional headers, stream without buffering, map 304, 412, 416 and storage unavailability (503 with `Retry-After`) to Platform-authored responses without upstream bodies or locations, and cancel upstream on client abort (research R6, FR-022, FR-023)
- [X] T083 [P] [US3] Create `src/platform/src/Herberger.Platform.Processing/Media/FfmpegSupervisor.cs` (at most 2 concurrent processes, timeout, exit code and stderr captured), `src/platform/src/Herberger.Platform.Processing/Media/MediaInspector.cs` (`ffprobe` JSON → recorded properties) and `src/platform/src/Herberger.Platform.Processing/Media/MediaPreparer.cs` (remux to fast-start MP4 without re-encoding); accepted formats and limits come from `HerbergerOptions.Media`; this is Platform-side inspection and preparation only, never detection or rendering (research R10, FR-024, FR-032)
- [X] T084 [US3] Create `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs`: inspect, prepare, then accept (set data-model.md Video.playback_key from the prepared rendition) or reject with a user-safe data-model.md Video.rejection_reason and next step; started when a video upload completes, reading data-model.md Video.source_key (FR-024, FR-025)
- [X] T085 [US3] Create `src/platform/src/Herberger.Platform.Api/Client/TeamsMatchesEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Client/VideosEndpoints.cs` per contracts/client-api.md (teams, matches with `If-Match`, archive with `If-Match` and an idempotent repeat, video upload sessions recording data-model.md Video.uploaded_by and Video.original_file_name, video list and detail, GET and HEAD playback via `MediaReadForwarder` returning 409 until accepted); administrators get the same team-scoped access as any other member (FR-004, FR-018, FR-019, FR-021)
- [X] T086 [US3] Create `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` (`GET /videos` by match or `videoId`, `DELETE /videos/{id}` with `If-Match` that sets data-model.md Video.deleted_at, hides the video at once, creates a data-model.md Media Deletion recording MediaDeletion.video_id and MediaDeletion.requested_by, and returns 202 with a `Location`, and `GET /media-deletions/{id}` per contracts/management-api.md Media) and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx` (confirmation naming the action; cleanup progress shown separately, directing the administrator to the operator while retrying persists); matching the paths committed in T076 (FR-026)
- [X] T087 [US3] Create `src/platform/src/Herberger.Platform.Processing/Media/MediaCleanupService.cs` with its commands and queries in `src/platform/src/Herberger.Platform.Persistence/MediaDeletions/` (each `.cs` + `.sql`): discover a deleted video's stored objects, including its analyses' artifacts and job logs, in durable batches, remove each one and confirm its removal, delete the analyses' attempt history (data-model.md JobAttemptEvent and JobAttemptRejection rows) with them, retry storage errors automatically, and report progress per contracts/management-api.md Media, following the transitions of data-model.md MediaDeletion.status and maintaining MediaDeletion.discovering, MediaDeletion.total_objects, MediaDeletion.remaining_objects, MediaDeletion.objects and MediaDeletion.completed_at; it waits for readiness and resumes from the database after a restart (FR-026, research R18)
- [X] T088 [US3] Add the auth, me, teams, matches and videos paths, including `HEAD` playback, to `src/shared/platform-api/client.v1.openapi.yaml`, documented where they are defined, first in this story and before its contract tests (T071, T072), which validate against it; `OpenApiDriftTests` fail for these paths until T085 implements them (FR-006, Principle VII)

**Checkpoint**: Coaches can sign in, manage matches, and upload and stream video through the published Client contract, and the US3 tests pass.

---

## Phase 6: User Story 5 - Trusted Contributor Supplies Compute Without Seeing Other Data (Priority: P2)

**Goal**: Registered Staff Managers discover and claim jobs; each container gets a credential
for one job attempt only; claims expire and retry by the agreed rules; revocation and final job
failure send the agreed emails.

**Independent Test**: Register a Manager, seed a detection job, claim it, and verify the job
credential reaches only that job and stops working when the attempt ends (quickstart §2 claim,
credential, expiry, outcome, revocation and resource-needs scenarios).

### Tests for User Story 5 ⚠️

> Write these tests first and confirm that they fail before implementation.

- [X] T089 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/StaffManagerContractTests.cs`: Manager endpoint responses validate against `staff.v1.openapi.yaml` through `ResponseSchemaValidator`; discovery returns only job ID, kind, resource needs and next attempt number; a claim returns the attempt's `traceId`; `GET /manager/me` returns the Manager's own registration; a revoked or unknown Manager gets 401; 20 concurrent claims on one job produce exactly one 201 and `409 conflict` for the rest (User Story 5 scenarios 1–3, FR-028, SC-010)
- [X] T090 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobCredentialIsolationTests.cs`: job endpoint responses validate against `staff.v1.openapi.yaml`; a job credential reads its own inputs with GET and HEAD, gets 404 for another job's input and 401 on Manager, Client and Management endpoints, and gets 401 after the attempt ends, including `GET /job`; after an outcome, and also after the analysis was withdrawn, only a repeated outcome report still returns the stored outcome, and a withdrawn attempt without a stored outcome gets 401 (research R17); a `GET /job` dependency outage returns 503 with `Retry-After` without ending the claim; `GET /job` returns the claim's `traceId`, and captured Platform log entries for the attempt's calls carry it, also for a call with a missing or different `traceparent` (User Story 5 scenarios 4–6, FR-029, FR-042, SC-003, research R19, Principle XI)
- [X] T091 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobOutcomeContractTests.cs`: completing an artifact upload publishes nothing; a successful outcome needs exactly one completed upload of the expected kind owned by the attempt, otherwise a non-disclosing 409 that is audited; a duplicate outcome report returns the first stored outcome and creates no second artifact or workflow step; a report with `resourceNeedsUnmet: true` is recorded as a failure; progress accepts only a percentage and outcomes carry no free text, the failure reason being written by the Platform from the known cause; any job can upload one `job-log` (`text/plain`, at most 10 MiB, a second returns 409) before its outcome, completing it publishes nothing and the log is not readable through Client endpoints; an administrator reads it through `GET /api/management/v1/job-attempts/{attemptId}/log` (404 when none), and a coach and the job credential get the documented denial; each claim, upload start and completion, expiry and outcome adds one history event in the same transaction, while progress reports add no event and appear as one grouped `progress` entry with their count, first and last time and last percentage; repeated rejected calls of one problem `type` for the attempt, made with the job credential or by the Manager holding the claim (for example a rejected release), appear as one rejection entry with its count and first and last time, and a release naming an attempt another Manager holds is recorded only in the access-denial audit; `GET /api/management/v1/job-attempts/{attemptId}/history` returns them with the trace ID to an administrator only (FR-028a, FR-031, FR-033, research R17, R19, Principle XI)
- [X] T092 [P] [US5] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ClaimExpiryTests.cs`: with `FakeTimeProvider`, 5 minutes without progress expires the attempt, invalidates its credential and makes the job available again; progress renews the claim; Manager clock values are ignored; a retried failure sends no email; the third failed or expired attempt marks the job failed, captures the active administrators who have notification emails on in that transaction, and later queues exactly one email per captured recipient in bounded pages, also when the Platform restarts between pages (User Story 5 scenario 7, User Story 4 scenario 7, FR-030, FR-038a, FR-038b, research R11)
- [X] T093 [P] [US5] First add the Staff Manager paths, including attempts, `GET /job-attempts/{attemptId}/log` and `GET /job-attempts/{attemptId}/history`, to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ManagerRevocationTests.cs`: revocation removes the Manager's access and invalidates its credentials at once; its open attempts end as failed in the background, with `settlementStatus` reporting `pending`, `retrying` and `completed` independently of email delivery; one revocation email goes to the registered contact address with no club data, whatever the members' notification settings (User Story 5 scenario 2, FR-010, FR-038a, contracts/management-api.md)
- [X] T094 [P] [US5] Write `src/platform/tests/unit/Herberger.Platform.UnitTests/Domain/JobTests.cs`: every allowed and forbidden job-state and attempt-result transition, the 3-attempt limit, the 5-minute expiry rule, and that an outcome with unmet resource needs is a failure (FR-028a, FR-030)

### Implementation for User Story 5

- [X] T095 [US5] Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210004_Processing.cs` with the tables for data-model.md Staff Manager Registration (StaffManagerRegistration.id, StaffManagerRegistration.display_name, StaffManagerRegistration.contact_email, StaffManagerRegistration.secret_hash, StaffManagerRegistration.status, StaffManagerRegistration.registered_by, StaffManagerRegistration.registered_at, StaffManagerRegistration.revoked_by, StaffManagerRegistration.revoked_at, StaffManagerRegistration.last_seen_at, StaffManagerRegistration.settlement_status), Analysis (Analysis.video_id, Analysis.requested_by, Analysis.workflow_instance_id, Analysis.stage, Analysis.stage_changed_at, Analysis.failure_reason), Job (Job.analysis_id, Job.kind, Job.required_cpu_cores, Job.required_memory_mib, Job.requires_gpu, Job.state, Job.attempt_count, Job.max_attempts, Job.failure_reason, Job.version), Job Attempt (JobAttempt.job_id, JobAttempt.attempt_number, JobAttempt.manager_id, JobAttempt.credential_hash, JobAttempt.claimed_at, JobAttempt.trace_id, JobAttempt.first_progress_at, JobAttempt.last_progress_at, JobAttempt.progress_report_count, JobAttempt.progress_percent, JobAttempt.ended_at, JobAttempt.result, JobAttempt.outcome_payload, JobAttempt.log_object_key, JobAttempt.log_size_bytes), Job Attempt Event (JobAttemptEvent.id, JobAttemptEvent.attempt_id, JobAttemptEvent.kind, JobAttemptEvent.occurred_at, JobAttemptEvent.detail), Job Attempt Rejection (JobAttemptRejection.attempt_id and JobAttemptRejection.error_type as the primary key, JobAttemptRejection.count, JobAttemptRejection.first_at, JobAttemptRejection.last_at), Artifact (Artifact.analysis_id, Artifact.job_attempt_id, Artifact.kind with a unique index on `(analysis_id, kind)`, Artifact.object_key, Artifact.content_type, Artifact.size_bytes, Artifact.deleted_at) and Job Failure Recipient (JobFailureRecipient.job_id, JobFailureRecipient.member_id, JobFailureRecipient.captured_at, JobFailureRecipient.enqueued_at), and the foreign keys from data-model.md UploadSession.owner_job_attempt_id to the Job Attempt table and from MediaDeletion.artifact_id to the Artifact table
- [X] T096 [P] [US5] Create `src/platform/src/Herberger.Platform.Domain/Processing/Job.cs`, `src/platform/src/Herberger.Platform.Domain/Processing/JobAttempt.cs` and `src/platform/src/Herberger.Platform.Domain/Processing/ResourceNeeds.cs` with the transitions of data-model.md Job.state and JobAttempt.result, the limits of data-model.md Job.attempt_count, Job.max_attempts and JobAttempt.attempt_number, the expiry rule on data-model.md JobAttempt.last_progress_at and JobAttempt.claimed_at, the resource needs of data-model.md Job.required_cpu_cores, Job.required_memory_mib and Job.requires_gpu, and failure when resource needs were unmet (FR-028a, FR-030)
- [X] T097 [P] [US5] Create `src/platform/src/Herberger.Platform.Domain/Notifications/NotificationRules.cs` for the job-failed rule (active administrators with data-model.md Member.notification_emails_enabled on) and the manager-revoked rule (data-model.md StaffManagerRegistration.contact_email, never filtered by member settings) (FR-038a, FR-038b)
- [X] T098 [US5] Create `src/platform/src/Herberger.Platform.Api/Authentication/StaffCredentials.cs` and `src/platform/src/Herberger.Platform.Api/Authentication/StaffCredentialHandler.cs`: 256-bit secrets with `hm_` and `hj_` prefixes stored as SHA-256 in data-model.md StaffManagerRegistration.secret_hash and JobAttempt.credential_hash, validated against PostgreSQL on every request (active per data-model.md StaffManagerRegistration.status, updating StaffManagerRegistration.last_seen_at); a job credential is valid only while data-model.md JobAttempt.ended_at is null and only for data-model.md JobAttempt.job_id, except that the mapped outcome endpoint replays a stored data-model.md JobAttempt.outcome_payload, also after the analysis was withdrawn (research R3, R17, FR-029, FR-031)
- [X] T099 [US5] Create Staff commands and queries in `src/platform/src/Herberger.Platform.Persistence/Staff/`: `RegisterManagerCommand` (uses a supplied `registrationId` as data-model.md StaffManagerRegistration.id; a duplicate returns 409 without disclosing or changing the secret), `GetManagerQuery`, `RevokeManagerCommand` (removes access at once and queues the revocation email; open attempts are settled in the background), `ListManagersQuery`, `ListManagerAttemptsQuery`, `ListAvailableJobsQuery` (oldest first, keyset pages, filters `kind`, `maxCpuCores`, `maxMemoryMib`, `gpuAvailable`), `ClaimJobCommand` (guarded update on data-model.md Job.state and Job.version; records data-model.md JobAttempt.manager_id, JobAttempt.claimed_at and a new W3C trace ID in JobAttempt.trace_id, research R19), `ReleaseClaimCommand`, `RecordProgressCommand` (one update that sets data-model.md JobAttempt.first_progress_at on the first report, JobAttempt.last_progress_at and JobAttempt.progress_percent, and increments JobAttempt.progress_report_count; it appends no history event), `ExpireStaleClaimsCommand` and `RecordOutcomeCommand` (stores the first outcome in data-model.md JobAttempt.outcome_payload and returns it on repeats; sets data-model.md JobAttempt.ended_at, JobAttempt.result and a Platform-authored data-model.md Job.failure_reason from the known cause, research R17); `ClaimJobCommand`, `ExpireStaleClaimsCommand` and `RecordOutcomeCommand` each append their data-model.md JobAttemptEvent.kind entry with its fixed JobAttemptEvent.detail in the same transaction; `RecordAttemptEventCommand` (upload start and completion), `RecordAttemptRejectionCommand` (one upsert on data-model.md JobAttemptRejection.attempt_id and JobAttemptRejection.error_type that increments JobAttemptRejection.count, keeps JobAttemptRejection.first_at and sets JobAttemptRejection.last_at) and `GetAttemptHistoryQuery` (the grouped `progress` entry from the attempt's progress fields, events in keyset pages of at most 100, plus every rejection) (research R19) (each `.cs` + `.sql`) (FR-010, FR-028, FR-031, FR-033)
- [X] T100 [US5] Create `src/platform/src/Herberger.Platform.Processing/Jobs/JobCoordinator.cs` (claim, release, progress, outcome; ends an attempt as failed, retries up to data-model.md Job.max_attempts, then marks the job failed and captures the eligible administrators as data-model.md JobFailureRecipient.member_id with JobFailureRecipient.captured_at in the same transaction, per research R11; publishes a Workflow Core `job-attempt-ended` event keyed by job) and `src/platform/src/Herberger.Platform.Processing/Jobs/ClaimExpiryService.cs` (hosted service every 30 seconds using `TimeProvider`; expiry is decided by the Platform clock alone) (FR-030, research R7)
- [X] T101 [US5] Create `src/platform/src/Herberger.Platform.Email/Outbox/JobFailureRecipientsEnqueuer.cs` with `src/platform/src/Herberger.Platform.Persistence/Email/EnqueueCapturedRecipientsPageCommand.cs` + `.sql`: queue one job-failed email per captured recipient whose data-model.md JobFailureRecipient.enqueued_at is null, in bounded pages, setting JobFailureRecipient.enqueued_at in the same transaction as each page's inserts, so a restart resumes without duplicates (FR-038a, FR-038b, research R11)
- [X] T102 [US5] Create `src/platform/src/Herberger.Platform.Processing/Jobs/ManagerRevocationSettlement.cs`: end a revoked Manager's open attempts as failed in the background, retry storage or database errors, and maintain data-model.md StaffManagerRegistration.settlement_status, reported by `GET /staff-managers/{id}`; it waits for readiness and resumes after a restart (FR-010, contracts/management-api.md Staff Managers)
- [X] T103 [P] [US5] Create the templates `src/platform/src/Herberger.Platform.Email/Templates/job-failed.{html,txt}.liquid` (job, analysis and failure reason) and `src/platform/src/Herberger.Platform.Email/Templates/manager-revoked.{html,txt}.liquid` (no club data) (FR-038a)
- [X] T104 [US5] Create `src/platform/src/Herberger.Platform.Api/Staff/ManagerEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs` per contracts/staff-api.md: job discovery, claim (returning the attempt's `traceId`), release and `GET /manager/me`; every Staff call about an attempt is logged under its trace ID whatever `traceparent` the caller sends, and a rejected call is recorded with `RecordAttemptRejectionCommand` under its problem `type` when its job credential identifies an attempt or when the authenticated Manager holds the attempt it names (data-model.md JobAttempt.manager_id); a Manager naming an attempt it does not hold is recorded only in the access-denial audit (research R19); job descriptor with resource needs and `traceId` (a dependency outage returns 503 with `Retry-After` without ending the claim); GET and HEAD input streaming via `MediaReadForwarder` (only listed inputs); progress with a percentage only; artifact upload sessions via `UploadSessionService` with the attempt as owner (the artifact kind and content type must match the job, except one `job-log` per attempt, stored in data-model.md JobAttempt.log_object_key and JobAttempt.log_size_bytes, research R19; upload start and completion record attempt history events); and the idempotent outcome report with no free text (FR-028, FR-028a, FR-029, FR-032, research R17)
- [X] T105 [US5] Create `src/platform/src/Herberger.Platform.Api/Management/StaffManagersEndpoints.cs` (register with data-model.md StaffManagerRegistration.display_name, StaffManagerRegistration.contact_email and an optional `registrationId`, recording StaffManagerRegistration.registered_by and StaffManagerRegistration.registered_at, returning the secret once; `GET /staff-managers/{id}` with `settlementStatus` and never the secret; revoke, recording StaffManagerRegistration.revoked_by and StaffManagerRegistration.revoked_at; list; attempts) and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx` (one-time secret display with copy; a lost registration response is checked by its exact ID within five seconds and never resubmitted automatically; revocation confirmation naming the action and its settlement progress; claimed jobs per Manager with result, failure reason, trace ID and a "View log" action reading `GET /job-attempts/{attemptId}/log` and a "History" view reading `GET /job-attempts/{attemptId}/history` that shows the grouped progress entry with its count, first and last time and last percentage, pages the events and lists rejections grouped by error type with their counts, research R19); matching the paths committed in T093 (FR-010, contracts/management-api.md)
- [X] T106 [US5] Add the Manager and job paths, including the declared resource needs, `HEAD` inputs and the upload session endpoints, to `src/shared/platform-api/staff.v1.openapi.yaml`, documented where they are defined, first in this story and before its contract tests (T089–T091), which validate against it; `OpenApiDriftTests` fail for these paths until T104 implements them (FR-006, FR-028a, Principle VII)

**Checkpoint**: Contributors can claim and complete jobs without access to other club data, and the US5 tests pass.

---

## Phase 7: User Story 4 - Coach Requests and Follows Video Analysis (Priority: P2)

**Goal**: Coaches request analysis of an accepted video and follow it through detection and
rendering to results; only the requesting coach is emailed about the outcome; administrators
see club-wide workflow state; deleting or archiving withdraws analyses and hides their results.

**Independent Test**: Request analysis, let a test Manager complete both jobs through the Staff
API, and follow progress and results through the Client API (quickstart §2 analysis
notification scenario; `AnalysisWorkflowTests`).

### Tests for User Story 4 ⚠️

> Write these tests first and confirm that they fail before implementation.

- [X] T107 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisWorkflowTests.cs`: a request creates a detection job with declared resource needs; detection success creates the render job; render success completes the analysis with both artifacts linked; a failed attempt that is retried returns the analysis to `waiting` without a failure reason; a final job failure fails the analysis with a user-safe reason the Platform derived from the known cause and a next action; archiving the match or its team, or deleting the video, withdraws the analysis and invalidates open credentials (User Story 4 scenarios 1–5, FR-027, FR-032, research R17)
- [X] T108 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisNotificationTests.cs`: only the requesting coach is emailed once on completion or final failure; other coaches of the team receive nothing; nothing is sent if the requester turned notification emails off, was revoked or is no longer assigned to the team (User Story 4 scenario 6, FR-038a, FR-038b)
- [X] T109 [P] [US4] First add the analysis and artifact paths to `src/shared/platform-api/client.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientAnalysesContractTests.cs`: analysis and artifact responses validate against `client.v1.openapi.yaml`; the status shows stage, `stageChangedAt`, failure reason (only after a final failure) and artifacts; requesting analysis of a non-accepted video returns 409; artifacts stream with range support and `HEAD` returns the same headers; the same denials as the other Client contract tests (FR-020, FR-025, FR-033, FR-042)
- [X] T110 [P] [US4] First add the Management analysis paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`, documented where they are defined; then write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/AnalysisMediaDeletionTests.cs`: deleting a video with a completed analysis removes every stored object of its analyses, including the overlay copy of the footage, confirmed by the deletion status, and the analyses and artifacts are no longer visible or streamable to coaches; `DELETE /artifacts/{id}` requires `If-Match` and removes the stored object; Management analysis responses validate against `management.v1.openapi.yaml` and show each artifact's kind and size but no content (FR-011, FR-013, FR-026, research R17, R18)

### Implementation for User Story 4

- [X] T111 [P] [US4] Create `src/platform/src/Herberger.Platform.Domain/Processing/Analysis.cs` with the transitions of data-model.md Analysis.stage (updating data-model.md Analysis.stage_changed_at; a retried attempt returns to `waiting`; data-model.md Analysis.failure_reason is set only on final failure, from the known cause, research R17), and extend `src/platform/src/Herberger.Platform.Domain/Notifications/NotificationRules.cs` with the analysis-outcome rule for data-model.md Analysis.requested_by, evaluated at the time of the outcome (FR-038a)
- [X] T112 [P] [US4] Add the default resource needs per job kind (`Herberger__Jobs__Detection__*`, `Herberger__Jobs__Render__*` from contracts/operations.md) to `src/platform/src/Herberger.Platform.Api/Configuration/HerbergerOptions.cs`, used to fill data-model.md Job.required_cpu_cores, Job.required_memory_mib and Job.requires_gpu on new jobs of data-model.md Job.kind (FR-028a)
- [X] T113 [US4] Create analysis commands and queries in `src/platform/src/Herberger.Platform.Persistence/Analyses/`: `CreateAnalysisCommand` (requires data-model.md Video.inspection_state `accepted`, per data-model.md Analysis.video_id; stores data-model.md Analysis.workflow_instance_id), `CreateJobCommand` (data-model.md Job.analysis_id), `AdvanceAnalysisStageCommand`, `WithdrawAnalysisCommand` (withdraws open jobs and ends their attempts), `CreateArtifactCommand` (reuses the existing artifact for the same data-model.md Artifact.analysis_id and Artifact.kind; data-model.md Artifact.job_attempt_id must belong to the analysis; records data-model.md Artifact.object_key, Artifact.content_type and Artifact.size_bytes), `DeleteArtifactCommand` (data-model.md Artifact.deleted_at), `GetAnalysisQuery`, `ListMatchAnalysesQuery`, `ListAnalysesByStageQuery` and `GetArtifactQuery`; the coach paths of `GetAnalysisQuery`, `ListMatchAnalysesQuery` and `GetArtifactQuery` filter on data-model.md Video.deleted_at, Artifact.deleted_at, Match.archived_at and Team.archived_at (each `.cs` + `.sql`) (FR-020, FR-026, FR-031)
- [X] T114 [US4] Create `src/platform/src/Herberger.Platform.Processing/Workflows/AnalysisWorkflow.cs`: create the detection job → wait for `job-attempt-ended` until success or final failure → create the render job → wait → complete, recording artifacts and enqueueing the requesting coach's email; a final failure or withdrawal ends the workflow; the Platform only coordinates and never detects or renders (research R7, FR-027, FR-032)
- [X] T115 [US4] Hook withdrawal through `WithdrawAnalysisCommand` into `src/platform/src/Herberger.Platform.Persistence/Matches/ArchiveMatchCommand.cs`, `src/platform/src/Herberger.Platform.Persistence/Teams/ArchiveTeamCommand.cs` (for every match of the team) and the video deletion in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`; deleting a video also soft-deletes its analyses' artifacts and removes their stored objects; extend `MediaEndpoints.cs` with `DELETE /artifacts/{id}` (with `If-Match`, creating a data-model.md Media Deletion recording MediaDeletion.artifact_id and returning 202 with a `Location`, and confirmation in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx`) and add it to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-026, edge cases)
- [X] T116 [P] [US4] Create the templates `src/platform/src/Herberger.Platform.Email/Templates/analysis-completed.{html,txt}.liquid` and `src/platform/src/Herberger.Platform.Email/Templates/analysis-failed.{html,txt}.liquid` (FR-038a)
- [X] T117 [US4] Create `src/platform/src/Herberger.Platform.Api/Client/AnalysesEndpoints.cs` per contracts/client-api.md (request analysis, list, detail with stage, `stageChangedAt`, failure reason and artifacts, GET and HEAD artifact streaming via `MediaReadForwarder`), matching the paths committed in T109 (FR-006, FR-020, FR-033)
- [X] T118 [US4] Create `src/platform/src/Herberger.Platform.Api/Management/AnalysesEndpoints.cs` and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Analyses.tsx` showing club-wide stage, last change, failure reason and each artifact's kind and size, with no artifact content (research R17), using the canonical artifact labels of `docs/ux-conventions.md`; matching the paths committed in T110 (FR-011, FR-013, FR-033)

**Checkpoint**: The full analysis flow works end to end through the published contracts, and the US4 tests pass.

---

## Phase 8: User Story 6 - Work Survives a Platform Restart (Priority: P2)

**Goal**: Workflows, claims and results survive restarts and continue within 60 seconds of
readiness.

**Independent Test**: Start analyses at different stages, restart the Platform host against the
same database, and check that each workflow keeps its state and continues (quickstart §4,
`WorkflowRecoveryTests`).

### Tests for User Story 6 ⚠️

> Write this test first and confirm that it fails before implementation.

- [X] T119 [US6] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs`: restart the Platform host against the same database with analyses waiting, claimed and completed; each keeps its stage and no completed result is lost; a claimed job's outcome reported after the restart is accepted; a claim whose Manager never returns expires under the normal rule; an outcome reported before and after the restart advances the workflow once with no duplicate artifact; workflows resume within 60 seconds of readiness (User Story 6 scenarios 1–4, FR-027, FR-031, SC-004)
- [X] T120 [US6] Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs` with a Compose restart scenario: with a job claimed and a durable workflow checkpoint stored, restart `platform` through Docker, verify that `init` runs again for the new startup before readiness, that the checkpoint and every completed result survive, and that the workflow continues within 60 seconds of readiness (User Story 6, SC-004, research R18)

### Implementation for User Story 6

- [X] T121 [US6] Create `src/platform/src/Herberger.Platform.Processing/Recovery/StartupReconciler.cs`: once readiness is reached, start Workflow Core and republish `job-attempt-ended` events for attempts whose stored outcome was not yet consumed by their workflow; register it in `src/platform/src/Herberger.Platform.Api/Program.cs` so no workflow or expiry processing starts before readiness (FR-027, FR-031)
- [X] T122 [US6] Make `ClaimExpiryService`, `EmailDispatcher`, `AbandonedUploadCleanup`, `MediaCleanupService`, `JobFailureRecipientsEnqueuer` and `ManagerRevocationSettlement` wait for readiness and recompute their state from the database on start, in `src/platform/src/Herberger.Platform.Processing/Jobs/ClaimExpiryService.cs`, `src/platform/src/Herberger.Platform.Email/Dispatch/EmailDispatcher.cs`, `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs`, `src/platform/src/Herberger.Platform.Processing/Media/MediaCleanupService.cs`, `src/platform/src/Herberger.Platform.Email/Outbox/JobFailureRecipientsEnqueuer.cs` and `src/platform/src/Herberger.Platform.Processing/Jobs/ManagerRevocationSettlement.cs`; the dispatcher fails a delivery found `sending` with an expired lease as "Delivery uncertain" (FR-030, FR-035, research R17)

**Checkpoint**: Restarts lose no work, and `WorkflowRecoveryTests` passes.

---

## Phase 9: User Story 7 - Developer Runs the Platform Locally (Priority: P3)

**Goal**: One command starts PostgreSQL, RustFS, initialization, the Platform and the Vite
development server; Staff components run separately.

**Independent Test**: Start the AppHost with Aspire's testing host and check readiness and the
resource list (quickstart §3, `AppHostSmokeTests`).

### Tests for User Story 7 ⚠️

> Write this test first and confirm that it fails before implementation.

- [X] T123 [US7] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/LocalDevelopment/AppHostSmokeTests.cs` with Aspire's testing host: all five resources start, `initialize` completes before the Platform, `/health/ready` reports `ready`, and no Staff or Client resource exists (User Story 7 scenarios 1 and 2, FR-040)

### Implementation for User Story 7

- [X] T124 [US7] Implement `src/platform/src/Herberger.Platform.AppHost/Program.cs`: PostgreSQL and a RustFS container with development parameters supplied as secrets, the Api project run once with `initialize`, the Api project waiting for that run to complete (checking `/health/ready` over its internal HTTP endpoint), and the Management Web UI Vite development server forwarding Management API calls to the Platform's HTTPS endpoint; no Staff or Client resources (FR-040, contracts/operations.md Local development)
- [X] T125 [US7] Update `src/platform/src/Herberger.Platform.AppHost/README.md` with the development prerequisites and the one-command start, stating that these are development prerequisites, not support claims, and that Staff components run separately against the published contracts (FR-040, FR-045)

**Checkpoint**: All user stories are independently functional.

---

## Phase 10: Polish & Cross-Cutting Concerns

**Purpose**: Automated performance measurement against a Compose stamp, hardening, release
documentation and the final run of every automated check.

- [X] T126 [P] Write the k6 scripts `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/management-ui.js` (thresholds: 95% of Management HTTP reads complete within 1 s), `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/media-range.js` (threshold: range-read first byte within 500 ms) and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/media-playback.js` (k6 browser: authenticated playback and seek each start within 2 s), the two media scripts run once per reference network profile of research R16 (wired club LAN and club Wi-Fi) through Toxiproxy, with seeding through the Management and Client APIs, and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/README.md` on running them against a Compose stamp (research R16, SC-005, Principle IX)
- [X] T127 Create `src/platform/actions/test/performance.py` and call it from `src/platform/actions/test/action.yml`: start a Compose stamp from `src/platform/deploy/workload/compose.yaml` with generated test secrets and a test operator environment and a Toxiproxy container in front of the Platform, wait for `/health/ready`, run the k6 scripts with thresholds that fail the run, the media scripts once per reference network profile of research R16 applied through Toxiproxy, drive concurrent video intake (two live FFmpeg or ffprobe processes) overlapping an authenticated batch from ten distinct Staff Managers, fail on a `platform` cgroup memory peak above 1 GiB, an OOM or a restart, and remove the stamp and its volumes afterwards even on failure; describe the step in `src/platform/actions/test/README.md` (quickstart §6, research R16, R18, Principle IX)
- [X] T128 [P] Add security headers in `src/platform/src/Herberger.Platform.Api/Hosting/SecurityHeaders.cs` (HSTS, a content-security policy suited to the built UI, `X-Content-Type-Options`, frame denial) and verify them in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Hosting/SecurityHeadersTests.cs` (FR-002)
- [X] T129 [P] Create `docs/platform-release-checklist.md`: each release publishes the exact deployment combinations it tested and claims nothing else, and records every release acceptance check with its results table: SC-002 operator time to ready, the SC-007 assistive-technology review and SC-008 unassisted member management from `quickstart.md` §7, and the SC-005 media-latency check on a club's network from `quickstart.md` §8, with GPU access, workload compatibility and unattended Docker availability each qualified separately (FR-045, Principle IV)
- [X] T130 [P] Update `src/platform/README.md`, `src/platform/src/Herberger.Platform.Api/README.md`, `src/platform/src/Herberger.Platform.Persistence/README.md`, `src/platform/src/Herberger.Platform.Storage/README.md` and `src/shared/platform-api/README.md` to describe what is now implemented and tested, without implying qualified support (Principle IV), and add to `src/platform/README.md` the documented local sequence that reproduces every CI check from a clean checkout through the block actions (research R18)
- [X] T131 Run every automated check in `quickstart.md` §1–6 through `src/platform/actions/prepare`, `src/platform/actions/build` and `src/platform/actions/test` from the repository root, and fix every failure in the files it points to until all pass, with the integration suite inside its 30-minute budget (research R17). The release acceptance checks in `quickstart.md` §7–8 (SC-002 operator time to ready, the SC-007 assistive-technology review, SC-008 unassisted member management and SC-005 on a club's network) are carried out at the Release level, as research R17 describes, not by this task and not before merge (Principle VII)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies. T001 first; T003 and T004 after it.
- **Foundational (Phase 2)**: Depends on Setup. Blocks all user stories. T013 must pass before any Workflow Core work.
- **User stories (Phases 3–9)**: Depend on Foundational; see the story dependencies below.
- **Polish (Phase 10)**: T126 and T127 need US1 (the Compose stamp) and US3 (media reads); T131 runs last, after every other task.

### User Story Dependencies

```mermaid
flowchart LR
    F[Foundational] --> US1[US1 Operator]
    F --> US2[US2 Administrator]
    F --> US3[US3 Coach media]
    F --> US7[US7 Local dev]
    US3 --> US5[US5 Staff claims]
    US5 --> US4[US4 Analysis]
    US3 --> US4
    US4 --> US6[US6 Restart recovery]
    US5 --> US6
```

- **US1, US2, US3 and US7**: Independent of each other once Foundational is done. The team tables and shared team queries are Foundational. US2 reuses `MemberTokenService` (T045) from US1; if US2 is built first, it creates that service.
- **US5**: Needs US3's upload sessions and media reads (T081, T082). Its tests seed jobs directly.
- **US4**: Needs US3 (accepted videos, `MediaEndpoints.cs`, `ArchiveMatchCommand`) and US5 (claim, expiry and outcome handling); its withdrawal hook (T115) also changes US2's `ArchiveTeamCommand`.
- **US6**: Needs US4 and US5 (workflows and claims to recover).

### Within Each User Story

- Tests are written first and must fail before implementation.
- Contract first: each story's OpenAPI paths are committed before its tests and implementation (Principle VII). Until an endpoint exists, `OpenApiDriftTests` fail for its paths; that is the expected failing test.
- Contract → tests → migration → domain → persistence → services and workflows → endpoints → UI pages.
- T088 is listed with User Story 3's implementation but runs before T071 and T072; T106 is listed with User Story 5's implementation but runs before T089–T091. Both commit the OpenAPI paths those contract tests validate against.

### Parallel Opportunities

- **Setup**: T002, T005, T006, T007, T008, T009, T010 and T011 can run in parallel after T004.
- **Foundational**: T014, T015, T016, T019, T020, T022, T028, T030, T031, T033, T035 and T036 can run in parallel; T038 and T039 once their targets exist.
- **Stories**: all test tasks marked [P] within a story run together; after Foundational, US1, US2, US3 and US7 can be worked on in parallel.
- **Polish**: T126, T128, T129 and T130 can run in parallel.

---

## Parallel Example: User Story 1

```text
# Tests first, together:
Task: "T040 InitializationTests.cs"
Task: "T041 ReadinessTests.cs"
Task: "T042 SecretsTests.cs"
Task: "T043 ComposeStampSmokeTests.cs"

# Then independent building blocks, together:
Task: "T044 EnsureClubCommand and CreateFirstAdministratorInvitationCommand"
Task: "T045 MemberTokenService.cs"
Task: "T046 invitation templates"
```

## Parallel Example: User Story 2

```text
Task: "T055 MemberTests.cs"
Task: "T056 MembersEndpointsTests.cs"
Task: "T057 TeamsEndpointsTests.cs"
Task: "T058 EmailAndAuditEndpointsTests.cs"
Task: "T059 e2e/administration.spec.ts"
Task: "T060 e2e/performance.spec.ts"

Task: "T061 Member domain operations"
Task: "T063 team administration commands"
Task: "T064 recovery templates"
```

## Parallel Example: User Story 3

```text
Task: "T071 ClientAuthContractTests.cs"
Task: "T072 Client teams, matches and videos contract tests"
Task: "T073 UploadSessionTests.cs"
Task: "T074 MediaIntakeTests.cs"
Task: "T075 MediaReadTests.cs"
Task: "T076 MediaDeletionTests.cs"

Task: "T078 Match and Video domain"
Task: "T080 match and video commands and queries"
Task: "T083 FFmpeg supervisor, inspector and preparer"
```

## Parallel Example: User Story 5

```text
Task: "T089 StaffManagerContractTests.cs"
Task: "T090 JobCredentialIsolationTests.cs"
Task: "T091 JobOutcomeContractTests.cs"
Task: "T092 ClaimExpiryTests.cs"
Task: "T093 ManagerRevocationTests.cs"
Task: "T094 JobTests.cs"

Task: "T096 Job, JobAttempt and ResourceNeeds domain"
Task: "T097 NotificationRules.cs"
Task: "T103 job-failed and manager-revoked templates"
```

## Parallel Example: User Story 4

```text
Task: "T107 AnalysisWorkflowTests.cs"
Task: "T108 AnalysisNotificationTests.cs"
Task: "T109 ClientAnalysesContractTests.cs"
Task: "T110 AnalysisMediaDeletionTests.cs"

Task: "T111 Analysis domain and outcome rule"
Task: "T112 job resource-need defaults"
Task: "T116 analysis templates"
```

## Parallel Example: User Stories 6 and 7

```text
# US6 and US7 touch different files and can run side by side once their prerequisites are done:
Task: "T119 WorkflowRecoveryTests.cs"
Task: "T123 AppHostSmokeTests.cs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 (Setup) and Phase 2 (Foundational), including the Workflow Core compatibility test (T013).
2. Complete Phase 3 (US1): a Compose stamp that initializes safely and reports ready.
3. **Stop and validate**: run `src/platform/actions/build` and `src/platform/actions/test` (quickstart §1–2 and §5).

### Incremental Delivery

1. Setup + Foundational → foundation ready.
2. US1 → a deployable, safely initialized stamp (MVP).
3. US2 → club administration in the Management Web UI.
4. US3 → coaches upload and stream video.
5. US5 → contributors can claim work.
6. US4 → full analysis with results and notifications.
7. US6 → restart safety verified.
8. US7 → one-command local development.
9. Polish → performance thresholds enforced by the test action, then the final run of every automated check.

Each increment keeps the earlier stories' tests passing through `src/platform/actions/test`.

### Parallel Team Strategy

1. The team completes Setup and Foundational together.
2. Then US1, US2, US3 and US7 proceed in parallel.
3. US5 starts once US3's upload and media-read services exist; US4 follows US5; US6 follows US4.

---

## Notes

- Tasks marked [P] touch different files and have no dependency on unfinished tasks.
- Story labels such as [US1] map tasks to the user stories in [spec.md](spec.md) for traceability.
- Every story's tests must fail before implementation and pass after it.
- Every task is completable and verifiable without a person; the release acceptance checks in quickstart §7–8 are carried out at release, never by a task and never before merge.
- Toolchain setup, build, checks and tests live only in `src/platform/actions/{prepare,build,test}`; pipelines only invoke them.
- Never add a separate UI container, workflow server, broker or cache, and never use Entity Framework in Platform code.
- Commit after each task or logical group, and stop at any checkpoint to validate the story on its own.

## Phase 11: Convergence

- [X] T132 CRITICAL: Complete the default keyboard-only and axe coverage in `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts` and its fixtures: exercise standalone artifact deletion and its cleanup receipt as well as video deletion; finish the invitation activation and recovery flows by keyboard; scan the usable account forms, not-found and session-unavailable views as well as the existing pages; keep fixture state independent and verify the corresponding keyboard focus, feedback and applicable axe rules per Constitution VIII, FR-015, US2/AC6, SC-007, contracts/management-api.md UI behavior requirements and T059 (partial)
- [X] T133 CRITICAL: Complete the 100 ms acknowledgement and 1 s p95 timing gate in `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts`: inventory submissions, dialogs, editors, filters and paged reads against the Management UI and cover the unmeasured action families, including account flows, member access/reinvite, team create/rename, Staff Manager registration/revocation and attempt details, video/artifact removal, email retry and settings; verify visible progress and final success or failure for background operations, and correct any uncovered feedback gaps without loosening the budgets per Constitution IX, FR-016, US2/AC5, SC-006 and contracts/management-api.md UI behavior requirements (partial)
- [X] T134 CRITICAL: Diagnose and fix the default Playwright accessibility run reaching “Session unavailable” instead of Settings on direct entry in `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts`; capture the failed session request’s status or transport failure in the test diagnostics without logging credentials, isolate fixture or readiness dependencies as needed in `e2e/global-setup.ts`, and prove the scan passes repeatedly in the full default browser suite without retrying, quarantining or skipping it per Constitution VII and T131 (partial)
- [X] T135 Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs` to persist and verify every analysis stage before and after restart, adding a held render claim and already failed and withdrawn analyses to the existing waiting/detecting/completed cases; verify stage timestamps and retained results do not change, the render claim can still finish within the existing readiness-to-recovery budget, and terminal workflows remain terminal per SC-004 and plan.md Performance Goals (partial)

## Phase 12: Convergence

- [X] T136 CRITICAL: Make Staff Manager settlement completion deterministic in `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` and its `global-setup.ts` fixture: the full default suite is intermittent: of four fresh runs in two back-to-back pairs, the second run of each pair failed with `Settlement pending` at the 5 s assertion deadline and the other two passed while `src/platform/src/Herberger.Platform.Processing/Jobs/ManagerRevocationSettlement.cs` sweeps every 5 s. Diagnose the observed status and sweep, synchronize the fixture with real settlement, and keep the background completion check separate from the 100 ms acknowledgement and 1 s p95 UI budgets. Check the email receipt and both media cleanup waits for the same timer-phase dependence; cover any affected path with a regression and prove the full suite passes on two fresh runs without retries, skips, or quarantine per Constitution VII, T060 and T131 (partial)
- [X] T137 CRITICAL: Complete Management feedback timing in `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts`: measure secret copy and registration recovery (`StaffManagers.tsx`), member and team submission check/retry (`CreationStatus.tsx`), session recheck (`routes.tsx`), retry receipt check (`EmailDeliveries.tsx`), and attempt-list/history pagination (`StaffManagers.tsx`, `DataTable.tsx`). Sweep the other asynchronous controls under the Management UI `src/` for the same omissions. Give unresolved clipboard writes visible pending feedback; assert the result of the current action, not stale text or a queued response counted as the terminal background outcome. Add a regression for each affected path and keep the 100 ms acknowledgement and 1 s p95 budgets per Constitution IX, FR-016, US2/AC5, SC-006 and contracts/management-api.md UI behavior requirements (partial)
- [X] T138 CRITICAL: Extend the default keyboard-only cases in `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts` to copy a Staff Manager secret, finish settlement and email-retry follow-up through their terminal status checks, page through attempt diagnostics, and complete manual invitation/team submission and Staff Manager registration recovery. Use deterministic fixtures to reach the recovery and paged states; verify keyboard focus, the displayed outcome, and axe on the affected surfaces. Sweep other administrative follow-up controls under the Management UI `src/` for the same coverage gap and add a keyboard regression per uncovered action per Constitution VIII, FR-015, US2/AC6, SC-007, contracts/management-api.md UI behavior requirements and T059 (partial)

## Phase 13: Convergence

- [X] T139 CRITICAL: Announce the current action's failure assertively inside the active Management dialog when it stays open. Fix non-field API failures in both the rename and coach assignment editors in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`, and job log, initial history and next history page failures in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`; the page-wide alert in `src/components/Notices.tsx` is outside the modal, and the local attempt error is plain text. Preserve field-specific errors and keyboard retry or dismissal, avoid duplicate announcements, and add a deterministic browser regression in `e2e/administration.spec.ts` for each failing request per Constitution VIII, FR-015, FR-016, T059 and T068 (partial)
- [X] T140 CRITICAL: Complete the Management timing gate in `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` against the actionable controls in `src/pages/`, `src/AppShell.tsx` and `src/components/`: measure coach-editor initial candidate loading and paging (`Teams.tsx` currently finishes its opening sample at the title), list navigation through the first page and ordinary successful `Load more` (not just a failed request and its retry), Staff Manager `Start over`, and sign-out from `NoPermission.tsx`. Cover other distinct unmeasured controls found by the inventory and map equivalent controls to the shared behavior already measured. Use deterministic fixtures and assert the current action's visible acknowledgement within 100 ms and final state in the unchanged one-second p95 gate; keep background completion separate per Constitution IX, FR-016, US2/AC5, SC-006 and contracts/management-api.md UI behavior requirements (partial)
- [X] T141 CRITICAL: Exercise paged administration by keyboard in `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts`: force the eligible coach in `src/pages/Teams.tsx` onto a later real cursor page, page to that coach, assign them and verify the saved roster; the current browser case selects a first-page coach and `Teams.test.tsx` only uses the mouse on the paged case. Cover the standalone `DataTable.tsx` next-page interaction outside Staff Manager diagnostics and any distinct paged administrative workflow not covered by the shared regression. Assert focus, the loaded content and the action's outcome, and run axe on the affected surfaces per Constitution VIII, FR-015, US2/AC6, SC-007, contracts/management-api.md UI behavior requirements and T059 (partial)

## Phase 14: Convergence

- [X] T142 CRITICAL: Announce field-specific rename and coach-roster save failures assertively inside the open dialog in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`, and announce a rejected copy operation assertively in the Staff Manager secret dialog in `src/pages/StaffManagers.tsx`. Keep the rename error associated with its field, associate roster errors with the selection, retain the manual copy instruction and polite copy success, and avoid duplicate page-wide announcements. Add keyboard regressions in `e2e/administration.spec.ts` for an invalid rename, a conflicting team name, a `memberIds` validation error, and clipboard rejection, verifying the in-dialog announcement and a usable next action per Constitution VIII, FR-015, T059 and T068 (partial)
- [X] T143 CRITICAL: Make failed initial job-log and attempt-history reads retryable directly from the active Staff Manager jobs dialog in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`. After a failed first read the enabled control for the same attempt and view currently leaves `AttemptDetails` and its load effect unchanged; the browser test only recovers by switching views. Make the same control or an explicit retry action issue a new read, preserve keyboard access, and show pending feedback and the current result. Add one direct keyboard retry regression per view in `e2e/administration.spec.ts` and measure both retries in `e2e/performance.spec.ts` under the existing 100 ms acknowledgement and 1 s p95 budgets per Constitution VIII and IX, FR-016, FR-017, US2/AC5, SC-006 and contracts/management-api.md UI behavior requirements (partial)

## Phase 15: Convergence

- [X] T144 CRITICAL: Eliminate silent no-op activations of `View log` and `History` after a successful read in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`: the same-attempt, same-view control stays enabled, but `readInitial` returns on existing data before giving any feedback. Clearly mark the already displayed view as current and non-actionable, or acknowledge the new activation and show its outcome under the existing 100 ms acknowledgement and one-second p95 budgets; do not count the stale result as feedback. Keep keyboard focus usable and preserve first-read retries and history pagination. Add one keyboard regression per control in `e2e/administration.spec.ts` and extend `e2e/performance.spec.ts` for any repeat action that remains enabled, per Constitution VIII and IX, FR-016, US2/AC5, SC-006, plan.md Performance Goals, contracts/management-api.md UI behavior requirements and T068 (partial)

## Phase 16: Convergence

- [X] T145 CRITICAL: Stop silently dropping actions on enabled rows in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx` (grant administrator access and invite again) and `src/platform/src/Herberger.Platform.ManagementUi/src/pages/EmailDeliveries.tsx` (retry a delivery). When another row's request is in flight, make any blocked controls visibly and programmatically unavailable with a clear busy state, or accept their actions and give each its own acknowledgement and final result. Preserve keyboard focus and the ability to act when the first request finishes. In `e2e/administration.spec.ts`, hold the first request deterministically and add a keyboard regression for each affected control; in `e2e/performance.spec.ts`, measure any action that remains available under the existing 100 ms acknowledgement and one-second p95 budgets, per Constitution VIII and IX, FR-016, US2/AC5, SC-006, plan.md Performance Goals, contracts/management-api.md UI behavior requirements and T068 (partial)

## Phase 17: Convergence

- [ ] T146 CRITICAL: Keep background follow-up checks deterministic in the default keyboard suite. In `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts`, the long walkthrough hit the 60-second test-wide deadline during the Staff Manager settlement poll even though `e2e/background-work.ts` gives that poll 20 seconds; the remaining workflow checks did not run. The same walkthrough passed on an isolated fresh stamp. Split the walkthrough into independently seeded keyboard scenarios so settlement, both media cleanup paths and email retry receipts each reach and assert their real terminal status without consuming a budget shared with unrelated scenarios. Keep the competing-row cases, all existing keyboard and axe coverage, and the separate 100 ms acknowledgement and one-second p95 timing checks. Demonstrate two fresh default-suite passes without retries, skips, quarantine or a blanket timeout increase, per Constitution VII, SC-007, contracts/management-api.md UI accessibility requirements, T059 and T131 (partial)
- [ ] T147 CRITICAL: Provision the trusted Aspire development certificate that `AppHostSmokeTests.cs` needs on a fresh Linux runner. The `src/platform/actions/{prepare,build,test}/action.yml` chain leaves the certificate untrusted: Vite then starts on HTTP and the advertised HTTPS health check times out; the same test passes with isolated development-certificate trust. In the Platform block actions, set up and verify disposable test-only trust for the integration command, without touching `.github/workflows/**`, weakening TLS or skipping the test. Verify from a clean environment with no pre-trusted developer certificate that the block's integration step serves the Management UI over HTTPS and proxies its Management API request, per Constitution Development Workflow and Quality Gates, plan.md automated checks, T011, T012 and T131 (missing)
