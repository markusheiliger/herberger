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
criteria that only a person can verify (SC-002, the review part of SC-007, and SC-008) are the
manual acceptance checks in [quickstart.md](quickstart.md) §7; reviewers carry them out at
review, and no task asks anyone to perform, observe or time anything.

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
- [X] T011 [P] Write `src/platform/actions/test/action.yml`: run the unit, integration and contract test projects and the Management Web UI `test` and `e2e` scripts, failing on the first failed suite (quickstart §2–5, Principle VII); the Compose stamp performance run is added in T123
- [X] T012 Rewrite `src/platform/actions/README.md` and `src/platform/actions/{prepare,build,test,package,deploy}/README.md`: each action is runnable on its own from the repository root, `prepare`, `build` and `test` together run every automated check in quickstart §1–6, any pipeline only invokes these actions, and no pipeline definition outside the block holds Platform-specific toolchain, build or test steps (constitution Architecture Constraints)

**Checkpoint**: The empty solution builds with warnings as errors through `src/platform/actions/build`, and `src/platform/actions/test` runs the (empty) suites.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Infrastructure every story needs: Workflow Core compatibility, data access,
migrations, object storage, authentication, authorization, errors, routing, configuration,
the email outbox and contract scaffolding.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T013 Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowCoreCompatibilityTests.cs`: start a trivial Workflow Core workflow with PostgreSQL persistence in its own `wfc` schema on .NET 10, stop the host, start a new host on the same database and verify the workflow resumes. If it cannot pass, stop and record an architecture change under Principle V instead of choosing a replacement (research R7 risk, Principle IV)
- [X] T014 [P] Create the integration test infrastructure in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Infrastructure/`: `PostgresFixture.cs` and `RustFsFixture.cs` (Testcontainers, real dependencies rather than mocks, FR-044), `SmtpCaptureServer.cs` (in-process SMTP sink that can also simulate an unreachable or rejecting relay) and `PlatformFactory.cs` (`WebApplicationFactory<Program>` with `FakeTimeProvider`, fixture connection strings and test secrets) (research R15)
- [X] T015 [P] Create domain primitives in `src/platform/src/Herberger.Platform.Domain/Common/`: `Ids.cs` (UUIDv7 generation), `DomainError.cs` and `Result.cs`; all time comes from an injected `TimeProvider` (data-model.md Conventions)
- [X] T016 [P] Create `src/platform/src/Herberger.Platform.Persistence/Sql/SqlResource.cs` (loads the co-located embedded `.sql` file for a command or query type, cached), an `EmbeddedResource` glob for `**/*.sql` in `src/platform/src/Herberger.Platform.Persistence/Herberger.Platform.Persistence.csproj`, `src/platform/src/Herberger.Platform.Persistence/PersistenceServiceCollectionExtensions.cs` (`NpgsqlDataSource`, transaction helper) and `src/platform/src/Herberger.Platform.Persistence/Paging/KeysetPage.cs` (keyset over `(created_at, id)`, default 50, maximum 100, opaque cursor; FR-021) (research R12)
- [X] T017 Create `src/platform/src/Herberger.Platform.Persistence/Migrations/MigrationRunner.cs`: FluentMigrator runner for the `app` schema with one transaction per migration, plus `GetAppliedVersionAsync` and `LatestVersion` used by readiness (research R8)
- [X] T018 Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210001_Foundation.cs`: the `citext` extension, the `app` schema and the tables for data-model.md Club (Club.id, Club.name, Club.created_at), Member (Member.email, Member.display_name, Member.is_administrator, Member.status, Member.password_hash, Member.security_stamp, Member.notification_emails_enabled, Member.access_failed_count, Member.lockout_end, Member.invited_by, Member.invited_at, Member.activated_at, Member.revoked_at, Member.version), Member Token (MemberToken.member_id, MemberToken.purpose, MemberToken.token_hash, MemberToken.expires_at, MemberToken.used_at), Email Delivery (EmailDelivery.template, EmailDelivery.recipient, EmailDelivery.model, EmailDelivery.status, EmailDelivery.attempt_count, EmailDelivery.next_attempt_at, EmailDelivery.last_error), Access Denial (AccessDenial.occurred_at, AccessDenial.caller_kind, AccessDenial.caller_id, AccessDenial.operation, AccessDenial.reason) and Data Protection Key; the single-club rule of data-model.md Club.id is enforced by the schema (FR-034)
- [X] T019 [P] Create `src/platform/src/Herberger.Platform.Storage/ObjectStore.cs` and `src/platform/src/Herberger.Platform.Storage/StorageServiceCollectionExtensions.cs`: AWSSDK.S3 client (path-style, configured endpoint, credentials from secrets), multipart create, upload-part, complete and abort, 60-second presigned GET used only inside the Platform, delete, and `EnsurePrivateBucketAsync` (research R5, R6, R8, FR-022)
- [X] T020 [P] Create `src/platform/src/Herberger.Platform.Domain/Members/Member.cs` with the state transitions of data-model.md Member.status, the meaning of data-model.md Member.is_administrator, and the last-active-administrator check (FR-012)
- [X] T021 Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210002_Teams.cs` with the tables for data-model.md Team (Team.id, Team.name with a unique index where Team.archived_at is null, Team.archived_at, Team.version) and Team Assignment (TeamAssignment.team_id, TeamAssignment.member_id, TeamAssignment.assigned_at). Teams are foundational because User Stories 2, 3 and 4 all depend on them
- [X] T022 [P] Create `src/platform/src/Herberger.Platform.Domain/Teams/Team.cs` (data-model.md Team.name, Team.archived_at)
- [X] T023 Create the shared team command and query in `src/platform/src/Herberger.Platform.Persistence/Teams/`: `SetTeamCoachesCommand.cs` + `.sql` (accepts any member whose data-model.md Member.status is not `revoked`, administrators included, per data-model.md TeamAssignment.member_id) and `ListTeamsQuery.cs` + `.sql` (all teams for Management endpoints; the calling member's assigned teams where data-model.md Team.archived_at is null on Client endpoints, whatever their Member.is_administrator value; FR-004)
- [X] T024 Create `src/platform/src/Herberger.Platform.Persistence/Members/MemberUserStore.cs` (Dapper implementation of Identity's user, password, email, security-stamp and lockout stores over data-model.md Member.password_hash, Member.security_stamp, Member.access_failed_count and Member.lockout_end) and `src/platform/src/Herberger.Platform.Persistence/Members/GetMemberForAuthQuery.cs` + `.sql`; never use Entity Framework stores (research R2)
- [X] T025 Create `src/platform/src/Herberger.Platform.Persistence/DataProtection/PostgresXmlRepository.cs` (`IXmlRepository` over the data-model.md Data Protection Key table) (research R2)
- [X] T026 Create authentication in `src/platform/src/Herberger.Platform.Api/Authentication/`: `ManagementCookieSetup.cs` (HttpOnly, Secure, SameSite=Strict, antiforgery header `X-XSRF-TOKEN`), `ClientBearerSetup.cs` (one-hour access tokens) and `MemberValidationHandler.cs`, which on every request reloads the member and rejects it when data-model.md Member.status is not `active` or data-model.md Member.security_stamp changed (FR-002, FR-008, research R2)
- [X] T027 Create authorization in `src/platform/src/Herberger.Platform.Domain/Authorization/AccessPolicy.cs` (the data-model.md Authorization Rules table; administrator access grants nothing extra on Client endpoints) and `src/platform/src/Herberger.Platform.Api/Authorization/Policies.cs` (Administrator, Coach, StaffManager and JobCredential policies, checked before any data is read; resource checks return 404 when revealing existence would leak data, 403 otherwise) (FR-003, FR-004, FR-005)
- [X] T028 [P] Create `src/platform/src/Herberger.Platform.Api/Problems/ProblemTypes.cs` and `src/platform/src/Herberger.Platform.Api/Problems/ProblemMapping.cs`: RFC 9457 documents with the slugs and statuses in contracts/http-conventions.md; every user-facing title and detail states what happened and what the caller can do next; `traceId` included; no stack traces, SQL, internal identifiers or object keys (FR-017, research R13)
- [X] T029 Create `src/platform/src/Herberger.Platform.Api/Authorization/DenialResultHandler.cs` and `src/platform/src/Herberger.Platform.Api/Authorization/AccessDenialRecorder.cs` with `src/platform/src/Herberger.Platform.Persistence/AccessDenials/RecordAccessDenialCommand.cs` + `.sql`: every authorization-caused 401, 403 and 404 returns a standard denial whose detail gives a next step without revealing whether the resource exists (FR-005, FR-017), and is recorded with data-model.md AccessDenial.caller_kind, AccessDenial.caller_id, AccessDenial.operation (route template only) and AccessDenial.reason; add `src/platform/src/Herberger.Platform.Persistence/AccessDenials/PurgeAccessDenialsCommand.cs` + `.sql`, run daily by a hosted service, for data-model.md AccessDenial.occurred_at older than 90 days
- [X] T030 [P] Create `src/platform/src/Herberger.Platform.Api/Routing/ApiRoutes.cs`: route groups `/api/management/v1`, `/api/client/v1`, `/api/staff/v1/manager` and `/api/staff/v1/job`; an unknown version returns `400 unsupported-version` listing the supported versions (FR-007); an unknown route returns a 404 problem with a next step (FR-017); a credential type used on the wrong prefix returns 401 (contracts/http-conventions.md)
- [X] T031 [P] Create `src/platform/src/Herberger.Platform.Api/Http/Paging.cs` (`limit` and `cursor` binding, `{ items, nextCursor }`, never an unbounded list) and `src/platform/src/Herberger.Platform.Api/Http/ETags.cs` (ETag from `version`, missing `If-Match` → 428, stale → 409) (FR-021, contracts/http-conventions.md)
- [X] T032 Create the email outbox: `src/platform/src/Herberger.Platform.Email/Outbox/EmailOutbox.cs` (enqueue inside the caller's transaction), `src/platform/src/Herberger.Platform.Persistence/Email/{EnqueueEmailCommand,ClaimDueEmailsQuery,MarkEmailSentCommand,MarkEmailAttemptFailedCommand}.cs` + `.sql`, `src/platform/src/Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` (hosted service; MailKit over the operator-configured relay only; automatic retries after 1, 5 and 15 minutes, then `failed`, per data-model.md EmailDelivery.status, EmailDelivery.attempt_count, EmailDelivery.next_attempt_at and EmailDelivery.last_error; removes single-use tokens from data-model.md EmailDelivery.model after sending; sends only the templates of data-model.md EmailDelivery.template to data-model.md EmailDelivery.recipient) and `src/platform/src/Herberger.Platform.Email/Templates/TemplateRenderer.cs` (Fluid, embedded HTML and text templates, HTML-encoded values, no user-supplied HTML) (FR-038, research R11)
- [X] T033 [P] Create `src/platform/src/Herberger.Platform.Api/Configuration/HerbergerOptions.cs` and `src/platform/src/Herberger.Platform.Api/Configuration/SecretsConfiguration.cs`: key-per-file provider for `/run/secrets`, options for Club, PublicBaseUrl, Database, ObjectStore, Smtp, Media, Jobs and ReverseProxy from contracts/operations.md, `ValidateOnStart`, a startup error that names a missing secret but never its value, and log redaction of secrets and credentials (FR-037, research R9)
- [X] T034 Create `src/platform/src/Herberger.Platform.ServiceDefaults/Extensions.cs` (OpenTelemetry logs, metrics and traces; `/health/live`) and the composition root `src/platform/src/Herberger.Platform.Api/Program.cs` wiring the Foundational services and serving the built Management Web UI from `wwwroot` with cache-busting file names, so production needs no separate UI container (FR-014)
- [X] T035 [P] Create `src/shared/platform-api/client.v1.openapi.yaml` and `src/shared/platform-api/staff.v1.openapi.yaml` with info, versioned servers, security schemes and the shared components (Problem, page wrapper, upload-session schemas) from contracts/http-conventions.md, documented where they are defined, and list both files in `src/shared/platform-api/README.md` (FR-006, FR-007, research R4)
- [X] T036 [P] Create `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` with info, the `/api/management/v1` server, the cookie security scheme and the shared components from contracts/http-conventions.md (contracts/management-api.md, research R4)
- [X] T037 Create `src/platform/tests/contract/Herberger.Platform.ContractTests/Infrastructure/OpenApiDriftTests.cs` (the generated OpenAPI document for each prefix equals its committed file: `/api/client/v1` and `/api/staff/v1` against `src/shared/platform-api`, `/api/management/v1` against `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`) and `src/platform/tests/contract/Herberger.Platform.ContractTests/Infrastructure/ResponseSchemaValidator.cs` (used by later contract and integration tests to validate real responses against the committed schemas) (FR-041, SC-009)
- [X] T038 [P] Write unit tests in `src/platform/tests/unit/Herberger.Platform.UnitTests/Http/`: `PagingTests.cs` (default 50, maximum 100, cursor round trip), `ETagsTests.cs` (428 and 409), `ProblemMappingTests.cs` (no internal details; every detail has a next step) and `ApiRoutesTests.cs` (`unsupported-version`, unknown route)
- [X] T039 [P] Write integration tests `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Email/EmailOutboxTests.cs` (a rolled-back transaction sends nothing; with the relay down the triggering action still succeeds and the delivery ends `failed` after 3 attempts with no further email; tokens are removed after sending) and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Authorization/AccessDenialRecordingTests.cs` (denials are recorded with the route template only and purged after 90 days on the fake clock) (FR-005, FR-044)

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
- [X] T041 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/ReadinessTests.cs`: a failing migration, an older schema version and an unreachable PostgreSQL or object store each keep `/health/ready` at 503 with the matching status (`initializing`, `initialization-failed`, `dependency-unavailable`), and every API, Web UI and Staff request returns `503 not-ready` or a retryable 503 (User Story 1 scenarios 2 and 5, FR-039, FR-043, SC-001)
- [X] T042 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/SecretsTests.cs`: a missing or unreadable secret stops `initialize` and the Platform with a message naming the secret, readiness is never reported, and captured logs never contain secret values (User Story 1 scenario 3, FR-037, FR-043)
- [X] T043 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs`: start `src/platform/deploy/workload/compose.yaml` with test secrets and a test operator environment, and verify that `init` exits with `0` before `platform` becomes healthy, that `postgres` and `rustfs` publish no host ports, that no service beyond the four documented ones exists, and that a start without the `smtp_password` secret fails with a message naming it; remove the stamp afterwards (quickstart §5, contracts/operations.md, FR-034, FR-035, SC-001)

### Implementation for User Story 1

- [X] T044 [P] [US1] Create `src/platform/src/Herberger.Platform.Persistence/Club/EnsureClubCommand.cs` + `.sql` (creates the single row only if absent, per data-model.md Club.id and Club.name) and `src/platform/src/Herberger.Platform.Persistence/Members/CreateFirstAdministratorInvitationCommand.cs` + `.sql` (an invited administrator per data-model.md Member.is_administrator, Member.status, Member.invited_at and Member.security_stamp, an invitation token per data-model.md MemberToken.purpose and MemberToken.expires_at, and a queued invitation email, all in one transaction; no-op when an administrator already exists, FR-036)
- [X] T045 [P] [US1] Create `src/platform/src/Herberger.Platform.Api/Authentication/MemberTokenService.cs`: 256-bit tokens stored only as a SHA-256 hash per data-model.md MemberToken.token_hash, invitation and recovery expiry per data-model.md MemberToken.expires_at, single use per data-model.md MemberToken.used_at, and the token kind per data-model.md MemberToken.purpose and MemberToken.member_id (research R2)
- [X] T046 [P] [US1] Create `src/platform/src/Herberger.Platform.Email/Templates/invitation.html.liquid` and `src/platform/src/Herberger.Platform.Email/Templates/invitation.txt.liquid` (link built from `PublicBaseUrl`; always sent, never filtered by notification settings) (FR-038)
- [X] T047 [US1] Create `src/platform/src/Herberger.Platform.Api/Initialization/InitializeCommand.cs` and run it from `src/platform/src/Herberger.Platform.Api/Program.cs` when started with `initialize`: validate configuration and secrets, run migrations in order, ensure the private bucket, ensure the club and the first-administrator invitation, then exit 0; any failure exits non-zero and names the failed step (contracts/operations.md, FR-035, FR-036)
- [X] T048 [US1] Create `src/platform/src/Herberger.Platform.Api/Readiness/ReadinessGate.cs` and `src/platform/src/Herberger.Platform.Api/Readiness/ReadinessMiddleware.cs`: compare the applied migration version with `MigrationRunner.LatestVersion`, check PostgreSQL and the object store, report `initializing`, `initialization-failed`, `dependency-unavailable` or `ready` on `/health/ready`, and return `503 not-ready` for every non-health request until ready, or a retryable 503 problem for operations whose dependency is unavailable, never recording media as stored when it is not (FR-035, FR-039)
- [X] T049 [US1] Create `src/platform/src/Herberger.Platform.Api/Hosting/TlsAndForwardedHeaders.cs`: Kestrel HTTPS from the `tls_certificate` and `tls_certificate_password` secrets, or trusted forwarded headers when `Herberger__ReverseProxy__Trusted` is set; never serve plain HTTP outside development (FR-002, research R9)
- [X] T050 [US1] Create `src/platform/src/Herberger.Platform.Api/Dockerfile`: multi-stage build (Node builds the Management Web UI into `wwwroot`, .NET publishes the Api), Linux runtime image with `ffmpeg` and `ffprobe`, non-root user; the default command serves and `initialize` runs initialization (research R1, R10, FR-014)
- [X] T051 [US1] Write `src/platform/deploy/workload/compose.yaml`: services `platform`, `init` (same image, `initialize`), `postgres` and `rustfs`; key-per-file secrets from contracts/operations.md mounted under `/run/secrets`; health checks; an internal network with no host ports for `postgres` and `rustfs`; `platform` depends on `init` with `service_completed_successfully` and on the others with `service_healthy`; no UI container, workflow server, broker or cache (FR-014, FR-034, FR-037)
- [X] T052 [P] [US1] Write `src/platform/deploy/workload/compose.caddy.yaml` with `src/platform/deploy/workload/Caddyfile` (optional automatic HTTPS for `HERBERGER_PUBLIC_HOST`, forwarding to `platform` in trusted reverse-proxy mode, `platform` publishing no port) and `src/platform/deploy/workload/compose.reverse-proxy.yaml` (the operator's own proxy in trusted reverse-proxy mode), per contracts/operations.md and research R9 (FR-002)
- [X] T053 [P] [US1] Update `src/platform/deploy/infrastructure/stamp.bicep`, `src/platform/deploy/infrastructure/cloud-init.yaml` and `src/platform/deploy/infrastructure/README.md` so the provisioned host runs `src/platform/deploy/workload/compose.yaml` unchanged, writes secrets only as key-per-file files at runtime, exposes only the Platform's HTTPS port, and claims no host operating system, CPU architecture or GPU support (FR-034, FR-037, FR-045)
- [X] T054 [US1] Rewrite `src/platform/deploy/README.md` and `src/platform/deploy/workload/README.md` with the operator steps from a clean machine to `/health/ready` reporting `ready` (the steps the SC-002 manual acceptance check follows), the secrets and configuration tables from contracts/operations.md, and update `src/platform/deploy/workload/operator.env.example` with placeholder values only; state that no host operating system or CPU architecture is claimed as supported (FR-037, FR-045)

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
- [X] T056 [P] [US2] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MembersEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` through `ResponseSchemaValidator`; inviting queues an email through the relay and activation creates an account with exactly the requested administrator access; revocation rejects the member's next request with no club data; a member without administrator access gets 403 with a contact in the problem detail; revoking or demoting the last administrator returns `409 last-administrator`; recovery always returns 202; an administrator assigned to one team reaches exactly that team on Client endpoints and is denied the others (User Story 2 scenarios 1, 3, 4 and 8, FR-004, FR-008, FR-012)
- [X] T057 [P] [US2] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/TeamsEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` through `ResponseSchemaValidator`; create, rename and archive; duplicate active names are rejected; any member who isn't revoked can be assigned, administrators included, and assigning a revoked member is rejected; changes are visible on the coach's next Client request; `If-Match` is enforced (User Story 2 scenario 2, FR-009)
- [X] T058 [P] [US2] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/EmailAndAuditEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` through `ResponseSchemaValidator`; failed deliveries are listed and an administrator retry queues them again; access denials are listed; the administrator can turn notification emails off and on (FR-005, FR-011, FR-038b)
- [X] T059 [P] [US2] Write Playwright tests `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts`, with `src/platform/src/Herberger.Platform.ManagementUi/e2e/global-setup.ts` (starts PostgreSQL and RustFS with Testcontainers, runs the Platform's `initialize` step, starts the Platform serving the built UI, and seeds an administrator and a coach) and `src/platform/src/Herberger.Platform.ManagementUi/e2e/global-teardown.ts`: sign in, invite, assign, revoke and archive using only the keyboard; axe reports no WCAG 2.2 AA violations on every page; domain terms match `docs/ux-conventions.md`; no match preparation, video review or presentation screens exist; a coach sees the no-permission page (User Story 2 scenarios 4, 6 and 7, FR-013, FR-015, SC-007)
- [X] T060 [P] [US2] Write Playwright timing tests `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` that measure, for representative Management actions (sign in, invite, assign coaches, revoke, archive), that visible acknowledgement appears within 100 ms and that 95% of actions show their final result within 1 s, failing the run when missed (User Story 2 scenario 5, FR-016, SC-006, quickstart §6)

### Implementation for User Story 2

- [X] T061 [P] [US2] Extend `src/platform/src/Herberger.Platform.Domain/Members/Member.cs` with invite, activate, grant or remove administrator access, change password, revoke and reinvite operations (data-model.md Member.status, Member.is_administrator, Member.security_stamp, Member.password_hash)
- [X] T062 [US2] Create member commands and queries in `src/platform/src/Herberger.Platform.Persistence/Members/`: `InviteMemberCommand`, `ActivateMemberCommand`, `SetAdministratorAccessCommand`, `RevokeMemberCommand`, `ReinviteMemberCommand`, `ListMembersQuery` and `SetNotificationSettingCommand` (each `.cs` + `.sql`; administrator-access and revocation changes use a guarded update that keeps at least one active administrator in the same transaction, FR-012; fields per data-model.md Member.email, Member.display_name, Member.notification_emails_enabled, Member.version, Member.invited_by, Member.invited_at, Member.activated_at and Member.revoked_at; revocation also revokes the member's refresh tokens once that table exists) (FR-008)
- [X] T063 [P] [US2] Create the administrator team commands in `src/platform/src/Herberger.Platform.Persistence/Teams/`: `CreateTeamCommand`, `RenameTeamCommand` and `ArchiveTeamCommand` (each `.cs` + `.sql`; data-model.md Team.name, Team.archived_at, Team.version), building on the team tables and shared queries from the Foundational phase (FR-009)
- [X] T064 [P] [US2] Create `src/platform/src/Herberger.Platform.Email/Templates/recovery.html.liquid` and `src/platform/src/Herberger.Platform.Email/Templates/recovery.txt.liquid` (always sent, never filtered by notification settings) (FR-038)
- [X] T065 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/AuthEndpoints.cs`: sign-in, sign-out, invitation activation, recovery request (always 202) and recovery reset per contracts/management-api.md, using `MemberTokenService` and Identity lockout; add the paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass
- [X] T066 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/MembersEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Management/TeamsEndpoints.cs` per contracts/management-api.md (paging, `If-Match`, the `last-administrator` problem, invitation email queued in the same transaction, coach assignment through `SetTeamCoachesCommand`); add the paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-008, FR-009, FR-012)
- [X] T067 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/EmailDeliveriesEndpoints.cs` (list failed, retry), `src/platform/src/Herberger.Platform.Api/Management/AccessDenialsEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Management/MeEndpoints.cs` (`GET /me`, `PATCH /me/notification-settings`), with `src/platform/src/Herberger.Platform.Persistence/Email/{ListEmailDeliveriesQuery,RetryEmailDeliveryCommand}.cs` + `.sql` (data-model.md EmailDelivery.status `failed → queued`, EmailDelivery.last_error shown) and `src/platform/src/Herberger.Platform.Persistence/AccessDenials/ListAccessDenialsQuery.cs` + `.sql`; add the paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-005, FR-011, FR-038a, FR-038b)
- [X] T068 [US2] Create the UI foundation in `src/platform/src/Herberger.Platform.ManagementUi/src/`: `api/client.ts` (fetch with cookie, `X-XSRF-TOKEN`, problem-document parsing, ETag handling), `components/` (pending indicator shown within 100 ms, final-state notice, confirmation dialog, accessible form fields and paged data table), `routes.tsx` and an app shell with a skip link and administration-only navigation, following `docs/ux-conventions.md` (FR-013, FR-015, FR-016, FR-017)
- [X] T069 [US2] Create the pages `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{SignIn,ActivateInvitation,Recovery,NoPermission}.tsx`; `NoPermission` tells a member without administrator access that they lack permission and whom to contact (User Story 2 scenario 4)
- [X] T070 [US2] Create the pages `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Members,Teams,EmailDeliveries,AccessDenials,Settings}.tsx` with component tests in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/` (FR-008, FR-009, FR-011, FR-038b)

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

- [X] T071 [P] [US3] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientAuthContractTests.cs`: responses validate against `client.v1.openapi.yaml` through `ResponseSchemaValidator`; token, refresh (each refresh token works once and rotates; reusing a rotated token revokes all of the member's refresh tokens) and logout; a revoked member gets 401; `GET /me` and `PATCH /me/notification-settings` (FR-038b, research R2)
- [X] T072 [P] [US3] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientTeamsMatchesContractTests.cs` and `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientVideosContractTests.cs`: responses validate against `client.v1.openapi.yaml`; lists are paged with at most 100 items; an administrator who isn't assigned to the team, a coach of another team, a revoked coach and an anonymous caller each get the documented denial on every endpoint, with no data or confirmation of existence, and each denial is recorded as an Access Denial (User Story 3 scenarios 1, 5 and 6, FR-004, FR-041, FR-042, SC-003)
- [X] T073 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs`: an interrupted upload resumes, a re-sent part replaces the old one, completion yields exactly one `pending` video, repeated completion returns the same result, sessions inactive for 24 hours are aborted (advance `FakeTimeProvider`), oversized uploads get 413; with the object store stopped during completion, the upload returns a retryable 503 and no video row is created; problem details for a missing or already completed upload give a next step (FR-017, FR-019, edge cases)
- [X] T074 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs`: generate small clips with FFmpeg at test time; H.264 in MKV is accepted with a fast-start MP4 rendition and recorded properties; an unsupported codec or a clip beyond the media limits is rejected with a reason and next step; no more than 2 FFmpeg or `ffprobe` processes run at once (User Story 3 scenarios 2 and 3, FR-024, FR-025)
- [X] T075 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaReadTests.cs`: `Range: bytes=1000000-` returns 206 and streams; `HEAD` and `If-Range` work; a cancelled read stops the upstream request; Platform memory stays flat while reading a 2 GiB object; object-store locations never appear in responses (User Story 3 scenario 4, FR-022, FR-023)
- [X] T076 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MediaDeletionTests.cs`: responses validate against `management.v1.openapi.yaml`; an administrator deletes a video with `If-Match`, its stored objects are removed, and coaches no longer see it; archiving a match or team hides its media without deleting it; revoking a member deletes no media (FR-026)

### Implementation for User Story 3

- [X] T077 [US3] Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210003_MatchesMedia.cs` with the tables for data-model.md Match (Match.id, Match.team_id, Match.title, Match.kickoff_at, Match.notes, Match.archived_at, Match.version), Upload Session (UploadSession.purpose, UploadSession.owner_member_id and UploadSession.owner_job_attempt_id with a check that exactly one is set, created without a foreign key because the Job Attempt table arrives in T094, UploadSession.target_key, UploadSession.s3_upload_id, UploadSession.declared_size, UploadSession.parts as a child table, UploadSession.status, UploadSession.last_activity_at), Video (Video.match_id, Video.uploaded_by, Video.original_file_name, Video.source_key, Video.playback_key, Video.inspection_state, Video.rejection_reason, Video.container, Video.video_codec, Video.audio_codec, Video.duration_ms, Video.width, Video.height, Video.frame_rate, Video.size_bytes, Video.deleted_at) and Member Refresh Token (MemberRefreshToken.member_id, MemberRefreshToken.token_hash, MemberRefreshToken.expires_at, MemberRefreshToken.revoked_at, MemberRefreshToken.replaced_by)
- [X] T078 [P] [US3] Create `src/platform/src/Herberger.Platform.Domain/Matches/Match.cs` (data-model.md Match.title, Match.notes stored and returned as plain text, Match.kickoff_at, Match.archived_at, Match.team_id) and `src/platform/src/Herberger.Platform.Domain/Media/Video.cs` with the transitions of data-model.md Video.inspection_state and the rule of data-model.md Video.rejection_reason
- [X] T079 [US3] Create Client authentication in `src/platform/src/Herberger.Platform.Api/Client/AuthEndpoints.cs` and `src/platform/src/Herberger.Platform.Persistence/Members/RefreshTokens/{IssueRefreshTokenCommand,RotateRefreshTokenCommand,RevokeRefreshTokenCommand}.cs` + `.sql`: token, refresh and logout per contracts/client-api.md, with refresh tokens per data-model.md MemberRefreshToken.token_hash, MemberRefreshToken.expires_at, MemberRefreshToken.revoked_at and MemberRefreshToken.replaced_by (reuse of a rotated token revokes every token of data-model.md MemberRefreshToken.member_id); revoked members get 401; plus `GET /me` and `PATCH /me/notification-settings` (FR-002, FR-038b)
- [X] T080 [P] [US3] Create match and video commands and queries in `src/platform/src/Herberger.Platform.Persistence/Matches/` (`ListTeamMatchesQuery`, `GetMatchQuery`, `CreateMatchCommand`, `UpdateMatchCommand`, `ArchiveMatchCommand`) and `src/platform/src/Herberger.Platform.Persistence/Videos/` (`ListMatchVideosQuery`, `GetVideoQuery`, `CreateVideoCommand`, `RecordInspectionCommand`, `DeleteVideoCommand`) (each `.cs` + `.sql`; keyset pages; coach queries filter on team assignment and on data-model.md Team.archived_at, Match.archived_at and Video.deleted_at; `RecordInspectionCommand` writes data-model.md Video.container, Video.video_codec, Video.audio_codec, Video.duration_ms, Video.width, Video.height, Video.frame_rate and Video.size_bytes; optimistic concurrency on data-model.md Match.version) (FR-018, FR-021)
- [X] T081 [US3] Create `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` and the commands and queries in `src/platform/src/Herberger.Platform.Persistence/Uploads/` (each `.cs` + `.sql`): create (part size 8–64 MiB, at most 10,000 parts, size limit per data-model.md UploadSession.declared_size), stream each part straight into an S3 multipart part (data-model.md UploadSession.parts, UploadSession.s3_upload_id, UploadSession.target_key never returned), list received parts, complete idempotently, abort (data-model.md UploadSession.status); the owner is a member or a job attempt (data-model.md UploadSession.owner_member_id, UploadSession.owner_job_attempt_id) and the session kind is data-model.md UploadSession.purpose; problem details for a missing or already completed upload state a next step (FR-017); add `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs` (hosted service aborting sessions whose data-model.md UploadSession.last_activity_at is 24 hours old) (research R5, FR-019)
- [X] T082 [US3] Create `src/platform/src/Herberger.Platform.Api/Media/MediaReadForwarder.cs`: authorize, presign a 60-second GET, forward with YARP `IHttpForwarder` passing `Range`, `If-Range` and conditional headers, stream the response without buffering, never expose the object-store location, and cancel upstream on client abort (research R6, FR-022, FR-023)
- [X] T083 [P] [US3] Create `src/platform/src/Herberger.Platform.Processing/Media/FfmpegSupervisor.cs` (at most 2 concurrent processes, timeout, exit code and stderr captured), `src/platform/src/Herberger.Platform.Processing/Media/MediaInspector.cs` (`ffprobe` JSON → recorded properties) and `src/platform/src/Herberger.Platform.Processing/Media/MediaPreparer.cs` (remux to fast-start MP4 without re-encoding); accepted formats and limits come from `HerbergerOptions.Media`; this is Platform-side inspection and preparation only, never detection or rendering (research R10, FR-024, FR-032)
- [X] T084 [US3] Create `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs`: inspect, prepare, then accept (set data-model.md Video.playback_key from the prepared rendition) or reject with a user-safe data-model.md Video.rejection_reason and next step; started when a video upload completes, reading data-model.md Video.source_key (FR-024, FR-025)
- [X] T085 [US3] Create `src/platform/src/Herberger.Platform.Api/Client/TeamsMatchesEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Client/VideosEndpoints.cs` per contracts/client-api.md (teams, matches with `If-Match`, archive, video upload sessions recording data-model.md Video.uploaded_by and Video.original_file_name, video list and detail, playback via `MediaReadForwarder` returning 409 until accepted); administrators get the same team-scoped access as any other member (FR-004, FR-018, FR-019, FR-021)
- [X] T086 [US3] Create `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` (`GET /videos`, `DELETE /videos/{id}` with `If-Match`, removing stored objects and setting data-model.md Video.deleted_at) and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx` with a confirmation dialog; add the paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-026)
- [X] T087 [US3] Add the auth, me, teams, matches and videos paths to `src/shared/platform-api/client.v1.openapi.yaml`, documented where they are defined, so that `OpenApiDriftTests` pass (FR-006)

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

- [X] T088 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/StaffManagerContractTests.cs`: Manager endpoint responses validate against `staff.v1.openapi.yaml` through `ResponseSchemaValidator`; discovery returns only job kind, resource needs and attempt number; a revoked or unknown Manager gets 401; 20 concurrent claims on one job produce exactly one 201 and `409 conflict` for the rest (User Story 5 scenarios 1–3, FR-028, SC-010)
- [X] T089 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobCredentialIsolationTests.cs`: job endpoint responses validate against `staff.v1.openapi.yaml`; a job credential reads its own inputs, gets 404 for another job's input and 401 on Manager, Client and Management endpoints, and gets 401 after the attempt ends, including `GET /job`; only a repeated outcome report still returns the stored outcome (User Story 5 scenarios 4–6, FR-029, FR-042, SC-003)
- [X] T090 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobOutcomeContractTests.cs`: a duplicate outcome report returns the first stored outcome and creates no second artifact or workflow step; artifacts from another attempt or of the wrong kind get 409; a report with `resourceNeedsUnmet: true` is recorded as a failure (FR-028a, FR-031, edge cases)
- [X] T091 [P] [US5] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ClaimExpiryTests.cs`: with `FakeTimeProvider`, 5 minutes without progress expires the attempt, invalidates its credential and makes the job available again; progress renews the claim; Manager clock values are ignored; a retried failure sends no email; the third failed or expired attempt marks the job failed and queues one email per active administrator who has notification emails on (User Story 5 scenario 7, User Story 4 scenario 7, FR-030, FR-038a, FR-038b)
- [X] T092 [P] [US5] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ManagerRevocationTests.cs`: revocation ends every open attempt as failed, invalidates its credentials and queues one revocation email to the registered contact address with no club data, whatever the members' notification settings (User Story 5 scenario 2, FR-010, FR-038a)
- [X] T093 [P] [US5] Write `src/platform/tests/unit/Herberger.Platform.UnitTests/Domain/JobTests.cs`: every allowed and forbidden job-state and attempt-result transition, the 3-attempt limit, the 5-minute expiry rule, and that an outcome with unmet resource needs is a failure (FR-028a, FR-030)

### Implementation for User Story 5

- [X] T094 [US5] Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210004_Processing.cs` with the tables for data-model.md Staff Manager Registration (StaffManagerRegistration.display_name, StaffManagerRegistration.contact_email, StaffManagerRegistration.secret_hash, StaffManagerRegistration.status, StaffManagerRegistration.registered_by, StaffManagerRegistration.registered_at, StaffManagerRegistration.revoked_by, StaffManagerRegistration.revoked_at, StaffManagerRegistration.last_seen_at), Analysis (Analysis.video_id, Analysis.requested_by, Analysis.workflow_instance_id, Analysis.stage, Analysis.stage_changed_at, Analysis.failure_reason), Job (Job.analysis_id, Job.kind, Job.required_cpu_cores, Job.required_memory_mib, Job.requires_gpu, Job.state, Job.attempt_count, Job.max_attempts, Job.failure_reason, Job.version), Job Attempt (JobAttempt.job_id, JobAttempt.attempt_number, JobAttempt.manager_id, JobAttempt.credential_hash, JobAttempt.claimed_at, JobAttempt.last_progress_at, JobAttempt.progress_percent, JobAttempt.ended_at, JobAttempt.result, JobAttempt.outcome_payload) and Artifact (Artifact.analysis_id, Artifact.job_attempt_id, Artifact.kind with a unique index on `(analysis_id, kind)`, Artifact.object_key, Artifact.content_type, Artifact.size_bytes, Artifact.deleted_at), and the foreign key from data-model.md UploadSession.owner_job_attempt_id to the Job Attempt table
- [X] T095 [P] [US5] Create `src/platform/src/Herberger.Platform.Domain/Processing/Job.cs`, `src/platform/src/Herberger.Platform.Domain/Processing/JobAttempt.cs` and `src/platform/src/Herberger.Platform.Domain/Processing/ResourceNeeds.cs` with the transitions of data-model.md Job.state and JobAttempt.result, the limits of data-model.md Job.attempt_count, Job.max_attempts and JobAttempt.attempt_number, the expiry rule on data-model.md JobAttempt.last_progress_at and JobAttempt.claimed_at, the resource needs of data-model.md Job.required_cpu_cores, Job.required_memory_mib and Job.requires_gpu, and failure when resource needs were unmet (FR-028a, FR-030)
- [X] T096 [P] [US5] Create `src/platform/src/Herberger.Platform.Domain/Notifications/NotificationRules.cs` for the job-failed rule (active administrators with data-model.md Member.notification_emails_enabled on) and the manager-revoked rule (data-model.md StaffManagerRegistration.contact_email, never filtered by member settings) (FR-038a, FR-038b)
- [X] T097 [US5] Create `src/platform/src/Herberger.Platform.Api/Authentication/StaffCredentials.cs` and `src/platform/src/Herberger.Platform.Api/Authentication/StaffCredentialHandler.cs`: 256-bit secrets with `hm_` and `hj_` prefixes stored as SHA-256 in data-model.md StaffManagerRegistration.secret_hash and JobAttempt.credential_hash, validated against PostgreSQL on every request (active per data-model.md StaffManagerRegistration.status, updating StaffManagerRegistration.last_seen_at); a job credential is valid only while data-model.md JobAttempt.ended_at is null and only for data-model.md JobAttempt.job_id, except for repeated outcome reports, which return the stored outcome (research R3, FR-029, FR-031)
- [X] T098 [US5] Create Staff commands and queries in `src/platform/src/Herberger.Platform.Persistence/Staff/`: `RegisterManagerCommand`, `RevokeManagerCommand` (ends open attempts as failed in the same transaction and queues the revocation email), `ListManagersQuery`, `ListManagerAttemptsQuery`, `ListAvailableJobsQuery` (oldest first, keyset pages, filters `kind`, `maxCpuCores`, `maxMemoryMib`, `gpuAvailable`), `ClaimJobCommand` (guarded update on data-model.md Job.state and Job.version; records data-model.md JobAttempt.manager_id and JobAttempt.claimed_at), `ReleaseClaimCommand`, `RecordProgressCommand` (data-model.md JobAttempt.progress_percent, JobAttempt.last_progress_at), `ExpireStaleClaimsCommand` and `RecordOutcomeCommand` (stores the first outcome in data-model.md JobAttempt.outcome_payload and returns it on repeats; sets data-model.md JobAttempt.ended_at, JobAttempt.result and Job.failure_reason) (each `.cs` + `.sql`) (FR-010, FR-028, FR-031)
- [X] T099 [US5] Create `src/platform/src/Herberger.Platform.Processing/Jobs/JobCoordinator.cs` (claim, release, progress, outcome; ends an attempt as failed, retries up to data-model.md Job.max_attempts, then marks the job failed and enqueues the job-failed emails in the same transaction; publishes a Workflow Core `job-attempt-ended` event keyed by job) and `src/platform/src/Herberger.Platform.Processing/Jobs/ClaimExpiryService.cs` (hosted service every 30 seconds using `TimeProvider`; expiry is decided by the Platform clock alone) (FR-030, research R7)
- [X] T100 [P] [US5] Create the templates `src/platform/src/Herberger.Platform.Email/Templates/job-failed.{html,txt}.liquid` (job, analysis and failure reason) and `src/platform/src/Herberger.Platform.Email/Templates/manager-revoked.{html,txt}.liquid` (no club data) (FR-038a)
- [X] T101 [US5] Create `src/platform/src/Herberger.Platform.Api/Staff/ManagerEndpoints.cs` and `src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs` per contracts/staff-api.md: job discovery, claim, release and `GET /manager/me`; job descriptor with resource needs, input streaming via `MediaReadForwarder` (only listed inputs), progress, artifact upload sessions via `UploadSessionService` with the attempt as owner (the artifact kind and content type must match the job), and the idempotent outcome report (artifacts from another attempt get 409) (FR-028, FR-028a, FR-029, FR-032)
- [X] T102 [US5] Create `src/platform/src/Herberger.Platform.Api/Management/StaffManagersEndpoints.cs` (register with data-model.md StaffManagerRegistration.display_name and StaffManagerRegistration.contact_email, recording StaffManagerRegistration.registered_by and StaffManagerRegistration.registered_at, returning the secret once; revoke, recording StaffManagerRegistration.revoked_by and StaffManagerRegistration.revoked_at; list; attempts) and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx` (one-time secret display with copy, revocation confirmation, claimed jobs per Manager); add the paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-010)
- [X] T103 [US5] Add the Manager and job paths, including the declared resource needs, to `src/shared/platform-api/staff.v1.openapi.yaml`, documented where they are defined, so that `OpenApiDriftTests` pass (FR-006, FR-028a)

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

- [X] T104 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisWorkflowTests.cs`: a request creates a detection job with declared resource needs; detection success creates the render job; render success completes the analysis with both artifacts linked; a final job failure fails the analysis with a user-safe reason and next action; archiving the match or its team, or deleting the video, withdraws the analysis and invalidates open credentials (User Story 4 scenarios 1–5, FR-027, FR-032)
- [X] T105 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisNotificationTests.cs`: only the requesting coach is emailed once on completion or final failure; other coaches of the team receive nothing; nothing is sent if the requester turned notification emails off, was revoked or is no longer assigned to the team (User Story 4 scenario 6, FR-038a, FR-038b)
- [X] T106 [P] [US4] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientAnalysesContractTests.cs`: analysis and artifact responses validate against `client.v1.openapi.yaml`; the status shows stage, `stageChangedAt`, failure reason and artifacts; requesting analysis of a non-accepted video returns 409; artifacts stream with range support; the same denials as the other Client contract tests (FR-020, FR-025, FR-033, FR-042)
- [X] T107 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/AnalysisMediaDeletionTests.cs`: deleting a video with a completed analysis removes its artifacts' stored objects, including the overlay copy of the footage, and the analyses and artifacts are no longer visible or streamable to coaches; `DELETE /artifacts/{id}` requires `If-Match` and removes the stored object; Management analysis responses validate against `management.v1.openapi.yaml` (FR-011, FR-026)

### Implementation for User Story 4

- [X] T108 [P] [US4] Create `src/platform/src/Herberger.Platform.Domain/Processing/Analysis.cs` with the transitions of data-model.md Analysis.stage (updating data-model.md Analysis.stage_changed_at, setting data-model.md Analysis.failure_reason on failure), and extend `src/platform/src/Herberger.Platform.Domain/Notifications/NotificationRules.cs` with the analysis-outcome rule for data-model.md Analysis.requested_by (FR-038a)
- [X] T109 [P] [US4] Add the default resource needs per job kind (`Herberger__Jobs__Detection__*`, `Herberger__Jobs__Render__*` from contracts/operations.md) to `src/platform/src/Herberger.Platform.Api/Configuration/HerbergerOptions.cs`, used to fill data-model.md Job.required_cpu_cores, Job.required_memory_mib and Job.requires_gpu on new jobs of data-model.md Job.kind (FR-028a)
- [X] T110 [US4] Create analysis commands and queries in `src/platform/src/Herberger.Platform.Persistence/Analyses/`: `CreateAnalysisCommand` (requires data-model.md Video.inspection_state `accepted`, per data-model.md Analysis.video_id; stores data-model.md Analysis.workflow_instance_id), `CreateJobCommand` (data-model.md Job.analysis_id), `AdvanceAnalysisStageCommand`, `WithdrawAnalysisCommand` (withdraws open jobs and ends their attempts), `CreateArtifactCommand` (reuses the existing artifact for the same data-model.md Artifact.analysis_id and Artifact.kind; data-model.md Artifact.job_attempt_id must belong to the analysis; records data-model.md Artifact.object_key, Artifact.content_type and Artifact.size_bytes), `DeleteArtifactCommand` (data-model.md Artifact.deleted_at), `GetAnalysisQuery`, `ListMatchAnalysesQuery`, `ListAnalysesByStageQuery` and `GetArtifactQuery`; the coach paths of `GetAnalysisQuery`, `ListMatchAnalysesQuery` and `GetArtifactQuery` filter on data-model.md Video.deleted_at, Artifact.deleted_at, Match.archived_at and Team.archived_at (each `.cs` + `.sql`) (FR-020, FR-026, FR-031)
- [X] T111 [US4] Create `src/platform/src/Herberger.Platform.Processing/Workflows/AnalysisWorkflow.cs`: create the detection job → wait for `job-attempt-ended` until success or final failure → create the render job → wait → complete, recording artifacts and enqueueing the requesting coach's email; a final failure or withdrawal ends the workflow; the Platform only coordinates and never detects or renders (research R7, FR-027, FR-032)
- [X] T112 [US4] Hook withdrawal through `WithdrawAnalysisCommand` into `src/platform/src/Herberger.Platform.Persistence/Matches/ArchiveMatchCommand.cs`, `src/platform/src/Herberger.Platform.Persistence/Teams/ArchiveTeamCommand.cs` (for every match of the team) and the video deletion in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`; deleting a video also soft-deletes its analyses' artifacts and removes their stored objects; extend `MediaEndpoints.cs` with `DELETE /artifacts/{id}` (with `If-Match` and confirmation in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx`) and add it to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-026, edge cases)
- [X] T113 [P] [US4] Create the templates `src/platform/src/Herberger.Platform.Email/Templates/analysis-completed.{html,txt}.liquid` and `src/platform/src/Herberger.Platform.Email/Templates/analysis-failed.{html,txt}.liquid` (FR-038a)
- [X] T114 [US4] Create `src/platform/src/Herberger.Platform.Api/Client/AnalysesEndpoints.cs` per contracts/client-api.md (request analysis, list, detail with stage, `stageChangedAt`, failure reason and artifacts, artifact streaming via `MediaReadForwarder`) and add the paths to `src/shared/platform-api/client.v1.openapi.yaml` (FR-006, FR-020, FR-033)
- [X] T115 [US4] Create `src/platform/src/Herberger.Platform.Api/Management/AnalysesEndpoints.cs` and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Analyses.tsx` showing club-wide stage, last change and failure reason; add the paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` (FR-011, FR-033)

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

- [X] T116 [US6] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs`: restart the Platform host against the same database with analyses waiting, claimed and completed; each keeps its stage and no result is lost; a claimed job's outcome reported after the restart is accepted; a claim whose Manager never returns expires under the normal rule; an outcome reported before and after the restart advances the workflow once with no duplicate artifact; workflows resume within 60 seconds of readiness (User Story 6 scenarios 1–4, FR-027, FR-031, SC-004)

### Implementation for User Story 6

- [X] T117 [US6] Create `src/platform/src/Herberger.Platform.Processing/Recovery/StartupReconciler.cs`: once readiness is reached, start Workflow Core and republish `job-attempt-ended` events for attempts whose stored outcome was not yet consumed by their workflow; register it in `src/platform/src/Herberger.Platform.Api/Program.cs` so no workflow or expiry processing starts before readiness (FR-027, FR-031)
- [X] T118 [US6] Make `ClaimExpiryService`, `EmailDispatcher` and `AbandonedUploadCleanup` wait for readiness and recompute their state from the database on start, in `src/platform/src/Herberger.Platform.Processing/Jobs/ClaimExpiryService.cs`, `src/platform/src/Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` and `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs` (FR-030, FR-035)

**Checkpoint**: Restarts lose no work, and `WorkflowRecoveryTests` passes.

---

## Phase 9: User Story 7 - Developer Runs the Platform Locally (Priority: P3)

**Goal**: One command starts PostgreSQL, RustFS, initialization, the Platform and the Vite
development server; Staff components run separately.

**Independent Test**: Start the AppHost with Aspire's testing host and check readiness and the
resource list (quickstart §3, `AppHostSmokeTests`).

### Tests for User Story 7 ⚠️

> Write this test first and confirm that it fails before implementation.

- [X] T119 [US7] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/LocalDevelopment/AppHostSmokeTests.cs` with Aspire's testing host: all five resources start, `initialize` completes before the Platform, `/health/ready` reports `ready`, and no Staff or Client resource exists (User Story 7 scenarios 1 and 2, FR-040)

### Implementation for User Story 7

- [X] T120 [US7] Implement `src/platform/src/Herberger.Platform.AppHost/Program.cs`: PostgreSQL and a RustFS container with development parameters supplied as secrets, the Api project run once with `initialize`, the Api project waiting for that run to complete, and the Management Web UI Vite development server proxying `/api` to the Api; no Staff or Client resources (FR-040)
- [X] T121 [US7] Update `src/platform/src/Herberger.Platform.AppHost/README.md` with the development prerequisites and the one-command start, stating that these are development prerequisites, not support claims, and that Staff components run separately against the published contracts (FR-040, FR-045)

**Checkpoint**: All user stories are independently functional.

---

## Phase 10: Polish & Cross-Cutting Concerns

**Purpose**: Automated performance measurement against a Compose stamp, hardening, release
documentation and the final run of every automated check.

- [X] T122 [P] Write the k6 scripts `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/management-ui.js` (thresholds: 95% of Management HTTP reads complete within 1 s) and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/media-range.js` (threshold: range-read first byte within 500 ms, leaving room for playback or seek within 2 s), with seeding through the Management and Client APIs, and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/README.md` on running them against a Compose stamp (research R16, SC-005, Principle IX)
- [X] T123 Extend `src/platform/actions/test/action.yml`: start a Compose stamp from `src/platform/deploy/workload/compose.yaml` with generated test secrets and a test operator environment, wait for `/health/ready`, run both k6 scripts with thresholds that fail the run, sample the `platform` container's memory during the run and fail when it exceeds 1 GiB, and remove the stamp and its volumes afterwards even on failure; describe the step in `src/platform/actions/test/README.md` (quickstart §6, research R16, Principle IX)
- [X] T124 [P] Add security headers in `src/platform/src/Herberger.Platform.Api/Hosting/SecurityHeaders.cs` (HSTS, a content-security policy suited to the built UI, `X-Content-Type-Options`, frame denial) and verify them in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Hosting/SecurityHeadersTests.cs` (FR-002)
- [X] T125 [P] Create `docs/platform-release-checklist.md`: each release publishes the exact deployment combinations it tested and claims nothing else, with GPU access, workload compatibility and unattended Docker availability each qualified separately (FR-045, Principle IV)
- [X] T126 [P] Update `src/platform/README.md`, `src/platform/src/Herberger.Platform.Api/README.md`, `src/platform/src/Herberger.Platform.Persistence/README.md`, `src/platform/src/Herberger.Platform.Storage/README.md` and `src/shared/platform-api/README.md` to describe what is now implemented and tested, without implying qualified support (Principle IV)
- [X] T127 Run every automated check in `quickstart.md` §1–6 through `src/platform/actions/prepare`, `src/platform/actions/build` and `src/platform/actions/test` from the repository root, and fix every failure in the files it points to until all pass. The manual acceptance checks in `quickstart.md` §7 (SC-002 operator time to ready, the human review part of SC-007, and SC-008 unassisted member management) are carried out by reviewers at review before merge, not by this task (Principle VII)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies. T001 first; T003 and T004 after it.
- **Foundational (Phase 2)**: Depends on Setup. Blocks all user stories. T013 must pass before any Workflow Core work.
- **User stories (Phases 3–9)**: Depend on Foundational; see the story dependencies below.
- **Polish (Phase 10)**: T122 and T123 need US1 (the Compose stamp) and US3 (media reads); T127 runs last, after every other task.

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
- **US4**: Needs US3 (accepted videos, `MediaEndpoints.cs`, `ArchiveMatchCommand`) and US5 (claim, expiry and outcome handling); its withdrawal hook (T112) also changes US2's `ArchiveTeamCommand`.
- **US6**: Needs US4 and US5 (workflows and claims to recover).

### Within Each User Story

- Tests are written first and must fail before implementation.
- Migration → domain → persistence → services and workflows → endpoints → OpenAPI documents and UI pages.
- Every endpoint task adds its paths to the committed OpenAPI document in the same task, so `OpenApiDriftTests` keep passing.

### Parallel Opportunities

- **Setup**: T002, T005, T006, T007, T008, T009, T010 and T011 can run in parallel after T004.
- **Foundational**: T014, T015, T016, T019, T020, T022, T028, T030, T031, T033, T035 and T036 can run in parallel; T038 and T039 once their targets exist.
- **Stories**: all test tasks marked [P] within a story run together; after Foundational, US1, US2, US3 and US7 can be worked on in parallel.
- **Polish**: T122, T124, T125 and T126 can run in parallel.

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
Task: "T088 StaffManagerContractTests.cs"
Task: "T089 JobCredentialIsolationTests.cs"
Task: "T090 JobOutcomeContractTests.cs"
Task: "T091 ClaimExpiryTests.cs"
Task: "T092 ManagerRevocationTests.cs"
Task: "T093 JobTests.cs"

Task: "T095 Job, JobAttempt and ResourceNeeds domain"
Task: "T096 NotificationRules.cs"
Task: "T100 job-failed and manager-revoked templates"
```

## Parallel Example: User Story 4

```text
Task: "T104 AnalysisWorkflowTests.cs"
Task: "T105 AnalysisNotificationTests.cs"
Task: "T106 ClientAnalysesContractTests.cs"
Task: "T107 AnalysisMediaDeletionTests.cs"

Task: "T108 Analysis domain and outcome rule"
Task: "T109 job resource-need defaults"
Task: "T113 analysis templates"
```

## Parallel Example: User Stories 6 and 7

```text
# US6 and US7 touch different files and can run side by side once their prerequisites are done:
Task: "T116 WorkflowRecoveryTests.cs"
Task: "T119 AppHostSmokeTests.cs"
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
- Every task is completable and verifiable without a person; the manual acceptance checks in quickstart §7 are done by reviewers, never by a task.
- Toolchain setup, build, checks and tests live only in `src/platform/actions/{prepare,build,test}`; pipelines only invoke them.
- Never add a separate UI container, workflow server, broker or cache, and never use Entity Framework in Platform code.
- Commit after each task or logical group, and stop at any checkpoint to validate the story on its own.

## Phase 11: Convergence

- [X] T128 CRITICAL: Gate readiness and background processing on success of the current one-shot initialization in `src/platform/src/Herberger.Platform.Api/Initialization/InitializeCommand.cs` and `src/platform/src/Herberger.Platform.Api/Readiness/ReadinessGate.cs`; distinguish a failed step from initialization in progress even with no migrations or an already-current database, and cover both cases in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/ReadinessTests.cs` per Constitution III / FR-035 / FR-039 / FR-043 (contradicts)
- [X] T129 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`, show loading and retryable failure states for coach candidates instead of treating a failed request as an empty list; prevent saving an incomplete selection and add a failed-load/retry regression in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/Teams.test.tsx` per Constitution VI / FR-008 / FR-017 (contradicts)
- [X] T130 CRITICAL: Replace fixed sleeps in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaReadTests.cs` with an explicit upstream-termination signal from `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Infrastructure/TcpRelay.cs`, retaining a bounded timeout and the assertion that most of the object was not transferred, per Constitution VII / T075 (contradicts)
- [X] T131 Make intake scheduling durable and idempotent across the upload commit and Workflow Core start in `src/platform/src/Herberger.Platform.Api/Client/VideosEndpoints.cs` and `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntake.cs`; test recovery of a committed pending video when the host stops before scheduling and the client retries in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` per FR-024 / FR-025 / T084 (partial)
- [X] T132 Preserve and retry object cleanup after a video or artifact deletion in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` and coordinate it with `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs` so in-flight preparation cannot leave a playback object behind; cover dependency loss and preparation overlapping deletion in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/AnalysisMediaDeletionTests.cs` per FR-026 / T086 / T112 (partial)
- [X] T133 Keep aborted and expired uploads eligible for cleanup until the store confirms their removal in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` and `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs`; verify a transient store failure does not strand multipart parts or make the partial upload visible in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` per FR-019 / T081 (partial)
- [X] T134 Retry delivery of committed job completions to Workflow Core during normal operation in `src/platform/src/Herberger.Platform.Processing/Jobs/JobCoordinator.cs` and `src/platform/src/Herberger.Platform.Processing/Recovery/StartupReconciler.cs`; add coverage in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs` proving a transient publish or reconciliation failure does not stall the analysis or advance it twice per FR-027 / FR-031 / FR-033 / T111 / T117 (partial)
- [X] T135 Add an automated measurement of the time to a playable first frame on initial playback and after seeking an accepted video through the authenticated Client contract, using a test-only player against the Compose performance stamp in `src/platform/actions/test/performance.sh`; enforce the 2-second budget separately from the existing 500 ms range first-byte budget per SC-005 / T122 / T123 (partial)
- [X] T136 Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts` to verify keyboard-only operation of the remaining administration actions, including administrator access changes, Staff Manager registration and revocation, media deletion, email retry, and notification settings, and check accessibility in the associated dialog and feedback states per US2/AC6 / FR-015 / SC-007 / T059 (partial)

## Phase 12: Convergence

- [X] T137 CRITICAL: Complete Management response-contract coverage in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/` using `ResponseSchemaValidator.Management` against live responses, including successful sign-in, sign-out and password reset; audit the remaining UI-consumed operations for equivalent coverage per Constitution VII / FR-041 / SC-009 (partial)
- [X] T138 CRITICAL: Distinguish expired or missing authentication from retryable service failures in `src/platform/src/Herberger.Platform.ManagementUi/src/session.tsx` and its consuming views; show pending and actionable failure feedback for sign-out and do not claim the session ended when the request failed, with component tests for load and sign-out failure and retry per Constitution VI / Constitution VIII / FR-016 / FR-017 (contradicts)
- [X] T139 Make analysis scheduling in `src/platform/src/Herberger.Platform.Processing/Workflows/AnalysisRequests.cs` and `src/platform/src/Herberger.Platform.Processing/Recovery/StartupReconciler.cs` durable and idempotent during normal operation; test that an already committed analysis whose start or instance-recording fails after startup produces exactly one workflow and detection job without a restart or a second request per FR-027 / US4/AC1 / T110 / T117 (partial)
- [X] T140 Reconcile object finalization with cancellation and expiry in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` and `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs`; test with the real object store that an object finalized before the completion transaction fails or loses to abort is removed on cleanup and never exposed as accepted, while a successful completion retains its object per FR-019 / T081 / T133 (partial)
- [X] T141 Include completed Staff upload objects that are not yet registered as artifacts in the durable video deletion cleanup in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`; coordinate settlement and in-flight uploads so withdrawn analyses cannot strand objects, and test deletion between Staff upload completion and workflow settlement in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/AnalysisMediaDeletionTests.cs` per FR-026 / T112 / T132 (partial)
- [X] T142 Require a completed output of the expected kind when accepting a successful detection or render outcome in `src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs`; document the conditional requirement in `src/shared/platform-api/staff.v1.openapi.yaml` and verify outcomes with omitted or empty output lists cannot advance the workflow, while failures and valid idempotent repeats still work, per FR-020 / US4/AC3 / US4/AC5 / T090 / T111 (partial)
- [X] T143 Distinguish queued email from confirmed delivery in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx` and `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`; point administrators to delivery status and verify that a successful administration action with unavailable SMTP does not claim delivery per FR-016 / FR-038 / FR-038a / US2/AC1 (partial)
- [X] T144 Implement and document the optional `matchId` filter for the Management video list in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`, `src/platform/src/Herberger.Platform.Persistence/Videos/ListVideosQuery.sql`, and `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`; add contract coverage that the filter excludes other matches and preserves bounded pagination per FR-026 / T086 / plan: Management API contract (missing)
- [X] T145 Update `src/platform/actions/README.md` and `src/platform/actions/test/README.md` to reflect the Compose range and first-frame checks already invoked by `src/platform/actions/test/action.yml` and its performance script, with the correct prerequisites and local command per T012 / T123 / T135 (contradicts)

## Phase 13: Convergence

- [X] T146 CRITICAL: Validate live Client playback and artifact `HEAD` responses and Staff input `HEAD` and successful artifact upload creation, part, completion and abort responses against their committed OpenAPI contracts in `src/platform/tests/contract/Herberger.Platform.ContractTests/{Client,Staff}/`; extend `Infrastructure/ResponseSchemaValidator.cs` to validate bodyless `HEAD` responses without requiring a problem body per Constitution VII / FR-006 / FR-041 / SC-009 / T075 / T089 / T106 (partial)
- [X] T147 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/components/usePagedList.ts` and `DataTable.tsx`, show actionable retryable feedback instead of an empty list when a page cannot be decoded, and prevent duplicate or stale Load more responses from changing the current list after a filter change or reload; add component regressions for both behaviors per Constitution VI / Constitution VIII / FR-016 / FR-017 (contradicts)
- [X] T148 Distinguish retryable object-store read failures from invalid media during probing and playback preparation in `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs` and `Media/{MediaInspector,MediaPreparer}.cs`; verify in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` that an outage after upload leaves the video pending and recovery accepts it without another upload, while an unreadable clip still receives an actionable rejection per FR-024 / FR-025 / US3/AC2 / US3/AC3 / T084 (partial)
- [X] T149 Remux the same video stream that passed inspection in `src/platform/src/Herberger.Platform.Processing/Media/{MediaInspector,MediaPreparer}.cs` and `Workflows/MediaIntakeWorkflow.cs`; add a real FFmpeg regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` proving that a clip with attached cover art produces a playable rendition of the validated motion video per FR-024 / US3/AC4 / T083 (partial)
- [X] T150 Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs` to restart with failed and withdrawn analyses and verify that their terminal state, last-change time and applicable failure reason survive without requeueing work, alongside the existing active and completed cases per SC-004 / FR-027 / T116 (partial)

## Phase 14: Convergence

- [X] T151 CRITICAL: Bound Staff outcome output lists in `src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs` and the dependent artifact and render-input collections in `src/platform/src/Herberger.Platform.Persistence/{Analyses,Staff}/`; document the bounds in the affected OpenAPI contracts, keep existing stored artifacts accessible without silently truncating them, and verify the limits with live contract tests per Constitution IX / FR-021 / T142 (contradicts)
- [X] T152 CRITICAL: Distinguish queued media cleanup from confirmed object removal in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`, `src/platform/src/Herberger.Platform.Processing/Media/MediaCleanup.cs`, and `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx`; preserve immediate hiding and durable retries, show progress and confirmed completion accurately, and verify video and artifact deletion during a store outage and after recovery per Constitution VIII / FR-016 / FR-026 / T132 (contradicts)
- [X] T153 CRITICAL: Show immediate pending feedback when copying a newly registered Staff Manager's secret in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`; test an unresolved clipboard write, success, and failure with the existing manual-copy instruction in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/StaffManagers.test.tsx` per Constitution VIII / FR-016 (contradicts)
- [X] T154 Keep the recorded part ETag consistent with the object store when replacements overlap or a request stops after S3 accepts a part in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` and `src/platform/src/Herberger.Platform.Persistence/Uploads/`; verify with real-store regressions in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` that retries can finish the original upload and preserve the correct replacement bytes per FR-019 / T073 / T081 (partial)
- [X] T155 Make a multipart upload reclaimable if S3 creates it but the Platform stops or fails before saving its session in `src/platform/src/Herberger.Platform.Api/Uploads/{UploadSessionService,AbandonedUploadCleanup}.cs`; verify with PostgreSQL and RustFS that recovery removes an untracked upload without touching active sessions or completed media per FR-019 / T081 / T133 (partial)
- [X] T156 Update `specs/20261221-210832-herberger-platform/quickstart.md` §6 with the existing Compose performance command and its separate 2-second first-frame and seek budget and 500 ms range first-byte budget per SC-005 / T135 (partial)

## Phase 15: Convergence

- [X] T157 CRITICAL: In `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`, acknowledge committed video and artifact deletions without waiting for object-store removal, and in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx` and `AppShell.tsx`, preserve visible queued status and confirmed completion across navigation; verify with a stalled store and a browser navigation regression per Constitution VIII / Constitution IX / FR-016 / FR-026 / SC-006 / T152 (contradicts)
- [X] T158 CRITICAL: Track retried email deliveries through their actual queued, sent or failed states in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/EmailDeliveries.tsx` and `src/platform/src/Herberger.Platform.Api/Management/EmailDeliveriesEndpoints.cs`; keep the failed-only list accurate, preserve visible retry progress and final feedback, and cover SMTP recovery and repeated failure with automated tests per Constitution VIII / FR-016 / FR-038a / US2/AC5 (contradicts)
- [X] T159 Align Staff input `GET` and `HEAD` in `src/shared/platform-api/staff.v1.openapi.yaml` with the conditional headers and responses of `src/platform/src/Herberger.Platform.Api/Media/MediaReadForwarder.cs`, including full-content fallback for a nonmatching `If-Range` and bodyless `HEAD` responses for 304, 412, 416 and 503; verify those cases against live responses in `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobCredentialIsolationTests.cs` per FR-006 / FR-023 / FR-041 / SC-009 / T146 (partial)
- [ ] T160 Isolate and fairly retry individual media intake scheduling failures in `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntake.cs` and `src/platform/src/Herberger.Platform.Persistence/Recovery/`; test in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` that a failing older start does not block later pending videos and that recovery starts each intake only once per FR-024 / FR-025 / US3/AC2 / T131 / T148 (partial)
- [ ] T161 Prevent repeatedly failing abandoned sessions and untracked multipart creations from monopolizing cleanup batches in `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs` and `src/platform/src/Herberger.Platform.Persistence/Uploads/{ListAbandonedUploadSessionsQuery.sql,UploadCreation.cs}`; cover newer eligible work behind a full failing batch and confirm failed cleanup remains retryable in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` per FR-019 / T133 / T155 (partial)
