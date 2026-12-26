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

- [X] T128 CRITICAL: Restrict forwarded headers in `TlsAndForwardedHeaders.cs` to configured trusted proxy peers; wire and document the trust configuration for both Compose proxy modes and add automated checks for accepted proxy traffic and rejected direct cleartext traffic per Constitution II, FR-002 and T049/T052 (contradicts)
- [X] T129 CRITICAL: Sanitize credential-bearing diagnostics before logging from `FfmpegSupervisor.cs` and the Platform's console and OpenTelemetry pipelines; add regression tests with synthetic process stderr, presigned URLs and secret values per Constitution II, FR-037 and T033 (contradicts)
- [X] T130 CRITICAL: Replace uncapped coach ID aggregates in the team API with bounded assignment pages, use an existence query for Client authorization, and keep the Management UI and its contract in sync with large-roster tests per Constitution IX, FR-021 and T023 (contradicts)
- [X] T131 CRITICAL: Keep archive and deletion withdrawal immediate, but persist workflow wakeups and process them in bounded, retryable batches rather than buffering and publishing every withdrawn job in the request; test large archives and restart recovery per Constitution IX, FR-016 and T112 (contradicts)
- [X] T132 CRITICAL: Make the Management coach picker show loading, actionable failure and retry states while fetching eligible members, and let administrators find and select members on later pages without losing selections; cover the failure and paging flows per Constitution VIII, FR-008/017 and T068/T070 (contradicts)
- [X] T133 CRITICAL: Add live contract checks for Staff artifact upload creation, part writes, completion and cancellation and Management sign-out, using the committed schemas and documented statuses and headers alongside the existing OpenAPI drift gate per Constitution VII, FR-041 and SC-009 (partial)
- [X] T134 CRITICAL: Enforce the five-minute claim deadline atomically when storing progress or the first outcome, preserve replay of a previously stored outcome, and add fake-clock tests for requests that cross the deadline between authentication and the write per Constitution II, FR-029/030 and T091/T098 (contradicts)
- [X] T135 Persist and retry media-object cleanup when an administrator deletes a video or artifact, including any rendition produced concurrently; test object-store failure, cancellation and restart without restoring deleted media to coaches per FR-026 and T086/T112 (partial)
- [X] T136 Make inspection scheduling durable with video upload completion and reconcile pending videos whose intake did not start; test retry and restart between the database commit and workflow submission per FR-019/024, US3/AC2 and T084 (partial)
- [X] T137 Require one completed, job-owned artifact of the expected kind before accepting job success, and ensure the workflow cannot advance or notify completion without committed detection results or overlay video as appropriate; cover missing and valid output in Staff contract and workflow tests per FR-020/027/033 and US4/AC3/5 (partial)
- [X] T138 Distinguish a failed non-migration bootstrap step from initialization still in progress, report the failed step through the readiness diagnostics where the host can respond, and verify the state clears on a successful retry without serving prematurely per FR-039, US1/AC2 and T041/T048 (partial)
- [X] T139 Store prepared playback renditions with bounded multipart writes when their sizes exceed the S3 single-PUT limit; cover large-rendition upload and failed-part cleanup while preserving the planned 20 GiB intake limit per FR-024, plan: media scale and T083 (partial)
- [X] T140 Add an automated authenticated playback and seek measurement on a representative local stamp to enforce the two-second start budget, keeping the existing 500 ms range first-byte check per SC-005, plan: media performance and T122/T123 (partial)
- [X] T141 Make repeated Client match archive requests return the contract's `204` for a coach still authorized on the team while preserving the standard denial for out-of-scope matches; add live contract coverage per FR-006/018 and T085 (contradicts)

## Phase 12: Convergence

- [X] T142 CRITICAL: Revalidate the Staff claim's deadline, active registration and withdrawal state when committing artifact upload mutations in `JobEndpoints.cs` and `UploadSessionService.cs`; test with a fake clock and concurrent claim termination so denied requests cannot persist a part or finalize an artifact per Constitution II, FR-029 and T134 (contradicts)
- [X] T143 CRITICAL: Make the Compose stamp return `503 not-ready` for API, Staff and Web UI requests after an initialization failure without letting the application serve; distinguish a failed first migration from initialization still running and test the failed step diagnostic and recovery after a successful retry on the stamp per US1/AC2, FR-035/039/043 and T041/T051/T138 (contradicts)
- [X] T144 CRITICAL: Keep Staff Manager revocation immediate while settling and announcing open attempts in durable bounded batches; also bound stale-claim batches and final-failure notification fan-out in `JobCoordinator.cs`; test large backlogs, retry after failure and delivery to every eligible administrator without duplicates per Constitution IX, FR-016/030/038a and T099 (contradicts)
- [X] T145 CRITICAL: Validate live Management sign-in and invitation activation responses against `management.v1.openapi.yaml`, including the documented sign-in cookies and activation success and denial statuses, alongside the existing OpenAPI drift and sign-out checks per Constitution VII, FR-041, SC-009 and T065/T133 (partial)
- [X] T146 Retry unscheduled analyses and unconsumed job outcomes in bounded batches while the stamp is running, and make settling a job replay-safe across the application commit and Workflow Core checkpoint; test transient submit and publish failures without restart and a restart at the detection-to-render handoff per FR-027/031, SC-004 and T111/T116/T117 (partial)
- [X] T147 Make multipart cleanup retryable through storage failure and restart after an upload closes, and reconcile objects left by a cancelled or failed completion in `UploadSessionService.cs` and `AbandonedUploadCleanup.cs`; test both Client and Staff uploads without publishing partial media or deleting a committed result per FR-019/026, the interrupted-upload edge case and T073/T081/T118 (partial)
- [X] T148 Record out-of-scope Staff claim release denials through the access-denial audit without changing the documented response; test that foreign and unknown claims produce the same denial and appear for administrators per FR-005 and T029/T101 (partial)

## Phase 13: Convergence

- [X] T149 CRITICAL: Complete live response-contract coverage for Management Web UI operations not already validated against `management.v1.openapi.yaml`, including recovery, members, teams and coach assignments, email retry, notification settings, media deletion, Staff Manager administration and analysis listing; extend `src/platform/tests/contract/Herberger.Platform.ContractTests/Management/` to check documented statuses, schemas and applicable headers alongside the drift gate per Constitution VII, FR-041, SC-009 and T145 (partial)
- [X] T150 CRITICAL: Make `src/platform/actions/build/action.yml` and `src/platform/actions/test/action.yml` independently runnable from a repository checkout without depending on local outputs or setup from a previously invoked Platform action; reuse preparation and build steps, keep the existing pipeline invocation working, and document and automatically verify clean-runner entry points per Constitution Architecture Constraints and T012 (contradicts)
- [X] T151 CRITICAL: Bound stdout and stderr capture while draining FFmpeg and ffprobe pipes in `src/platform/src/Herberger.Platform.Processing/Media/FfmpegSupervisor.cs`; handle oversized inspection output explicitly, preserve cancellation and credential-safe diagnostics, and test a process that emits more than each capture limit per Constitution IX, plan: bounded work and the 1 GiB memory budget, and T129 (contradicts)
- [X] T152 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Members,Recovery,StaffManagers}.tsx`, distinguish a queued invitation, recovery or revocation email from SMTP delivery and distinguish immediately revoked Staff access from background attempt settlement; cover the notices in page tests and update browser assertions that expect confirmed delivery on enqueue per Constitution VIII, FR-016/038a and T144 (contradicts)
- [X] T153 Keep intake pending when the object store temporarily cannot serve the source to ffprobe or FFmpeg instead of treating the failure as unreadable footage; update `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs` and cover an interrupted object-store read, automatic recovery and genuinely invalid input in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` per FR-024/025/039, US3/AC2–3 and the object-store outage edge case (partial)
- [X] T154 Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to measure currently untimed administrative actions, including team and member edits, Staff Manager changes, media deletion, email retry and settings; cover visible failure feedback as well as success and enforce the 100 ms acknowledgement and 95% within 1 s budgets per FR-016, US2/AC5 and SC-006 (partial)

## Phase 14: Convergence

- [X] T155 CRITICAL: Add live contract checks for successful and denied `HEAD` requests on Client video and artifact streams and Staff job inputs in `Herberger.Platform.ContractTests`; verify the committed operations and statuses, applicable range and media headers, and empty response bodies per Constitution VII, FR-006/023/041, SC-009 and T072/T089/T106 (partial)
- [X] T156 CRITICAL: Make the Management `NoPermission` sign-out show pending and final feedback like `AppShell`, and distinguish unavailable or failed `/me` checks from a signed-out session in `session.tsx` and `routes.tsx`; test denied users signing out and recovering from transient session-check failures on initial load and after sign-in per Constitution VIII, FR-016/017 and T068/T069 (contradicts)
- [X] T157 CRITICAL: Make `usePagedList.ts` discard stale next-page responses after a reload or filter switch and prevent duplicate in-flight loads; make `DataTable.tsx` announce a next-page failure and allow retry without discarding existing rows, with tests for overlapping requests and recovery per Constitution VIII, FR-016/017 and T068 (contradicts)
- [X] T158 CRITICAL: Keep `EmailDeliveries.tsx` consistent with the active status filter when an email is requeued and show its eventual delivery success or failure without a manual reload; test a successful retry and a retry that fails again per Constitution VIII, FR-011/016/038a and T070 (contradicts)
- [X] T159 CRITICAL: Extend the Playwright performance gate in `e2e/performance.spec.ts` to measure sign-out, invitation activation, and account recovery request and reset submissions against the existing 100 ms acknowledgement and 95% within 1 s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T154 (partial)
- [X] T160 Record Staff authorization denials produced by write-time claim rechecks for progress, outcome and artifact upload mutations through the access-denial audit; preserve the existing denial and outcome replay responses, and test that an in-flight request refused after its claim ends produces one audit entry per FR-005/029 and T134/T142/T148 (partial)
- [X] T161 Make Client and Staff multipart upload creation recoverable when object storage creates the upload but `UploadSessionService.CreateAsync` cannot commit its session; test cancellation or database failure across restart, with bounded cleanup that preserves tracked uploads per FR-019, the interrupted-upload edge case and T081/T118/T147 (partial)
- [X] T162 Reclaim completed Staff uploads that cannot become published results, including uploads from ended unsuccessful attempts and unused uploads from successful attempts, without deleting the winning upload before workflow settlement or removing committed artifacts; test bounded retry and restart behavior per FR-026/027, plan: bounded work and T137/T147 (partial)

## Phase 15: Convergence

- [X] T163 CRITICAL: Gate Compose readiness on the current startup's initialization result in `src/platform/deploy/workload/compose.yaml` and `src/platform/src/Herberger.Platform.Api/{Initialization/InitializationStatusFile,Readiness/ReadinessGate}.cs`, without losing diagnostic `503 not-ready` responses. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs` to verify that a previously initialized stamp does not serve before rerun success and that a failed first migration remains diagnosable until a successful retry per Constitution III, FR-035/039/043, US1/AC2/4 and T143 (contradicts)
- [X] T164 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Media,Analyses}.tsx`, distinguish immediate removal from coach access from queued physical deletion, and surface cleanup progress and final success or actionable failure through a Management API backed by `src/platform/src/Herberger.Platform.Processing/Recovery/MediaCleanupService.cs`. Update the Management contract and cover delayed cleanup, object-store retry and final feedback in contract, integration and UI tests per Constitution VIII, FR-016/026 and T135 (contradicts)
- [X] T165 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`, acknowledge copying the one-time secret immediately, prevent duplicate clipboard writes while pending and announce the final result without announcing the secret itself. Add controlled-promise UI tests for success and failure and measure acknowledgement in `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` per Constitution VIII/IX, FR-016/017 and T102/T154 (contradicts)
- [X] T166 CRITICAL: Announce successful page loads and keep keyboard focus in a useful location after the final page removes the load-more control in `src/platform/src/Herberger.Platform.ManagementUi/src/components/DataTable.tsx`. Extend component and keyboard browser tests for intermediate and final pages without regressing the existing failure and retry behavior per Constitution VIII, FR-015/016, US2/AC6 and T157 (contradicts)
- [X] T167 Persist playback-rendition multipart initiation and reconcile stranded uploads in bounded, retryable batches across interruption and restart in `src/platform/src/Herberger.Platform.Storage/ObjectStore.cs` and `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs`, reusing the durable cleanup machinery where possible. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` to verify failed abort recovery without disturbing a committed rendition per FR-024/026, plan: bounded work and T139/T161 (partial)

## Phase 16: Convergence

- [X] T168 CRITICAL: Make the Compose stamp recover after Docker automatically restarts the Platform without a Compose invocation or operator action. Update `src/platform/deploy/workload/compose.yaml` and the initialization handshake so a separate one-shot initialization runs for the new process, stale success does not open the readiness gate, and failures still return diagnostic `503 not-ready`. Update the workload runbook and add Compose smoke coverage that restarts only the Platform process and verifies readiness and workflow recovery per US1/AC4, US6/AC1–3, FR-027/035/036/039, SC-004 and T163 (contradicts)
- [X] T169 CRITICAL: Keep video deletion and workflow withdrawal immediately effective, but replace the unbounded artifact and completed-upload key materialization in `Management/MediaEndpoints.cs`, `Persistence/Analyses/DeleteVideoArtifactsCommand.sql` and `Persistence/Recovery/MediaCleanupQueue.cs` with durable, bounded cleanup discovery and progress accounting. Add an integration test with more related objects than one batch, including retry and restart, and verify the deletion does not report completion before all objects are handled per Constitution IX, FR-016/026 and T135/T162/T164 (contradicts)
- [X] T170 CRITICAL: Preserve administrator-visible progress and final results for media deletion and email retry when the initiating page is left or reloaded. Replace page-local tracking in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Media,Analyses,EmailDeliveries}.tsx` with tracking that can resume against the authenticated status APIs, and test navigation and reload before both cleanup failure/retry and final completion without duplicating notifications per Constitution VIII, FR-016/026/038a, US2/AC5 and T158/T164 (contradicts)
- [X] T171 CRITICAL: Make `A_cancelled_read_stops_the_upstream_request` in `Media/MediaReadTests.cs` deterministic by coordinating `Infrastructure/TcpRelay.cs` with the reader and observing termination of the upstream response instead of sampling byte counts after fixed sleeps. Retain the real object-store dependency and assert that cancellation stops a response with data still outstanding per Constitution VII, FR-023, the cancelled-read edge case and T075/T082 (contradicts)

## Phase 17: Convergence

- [X] T172 CRITICAL: Make the Management UI recover committed video and artifact deletions and email retries when the initiating tab reloads or loses the response before `BackgroundOperations.tsx` can record it. Reconcile submissions against authenticated operation status without repeating a deletion or sending another email; add regression tests that withhold the response until after reload and verify progress and final feedback per Constitution VIII, FR-016/026/038a, US2/AC5 and T170 (partial)
- [X] T173 CRITICAL: Track background attempt settlement after Staff Manager revocation in `StaffManagers.tsx`, backed by durable settlement state exposed through `Management/StaffManagersEndpoints.cs`. Keep access revocation immediate, show pending, retry and completed states separately from email delivery, and cover delayed settlement and retry in live contract, integration and UI tests per Constitution VIII, FR-010/016, US2/AC5 and T144/T152 (partial)
- [X] T174 CRITICAL: Keep active analysis stages and Staff job attempts current in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Analyses,StaffManagers}.tsx` without requiring navigation or reload. Use bounded refreshes that preserve paging, filters and keyboard focus, and test progress, completion, failure and recovery from a temporary refresh error per Constitution VIII, FR-011/015/033 and T102/T115 (partial)
- [X] T175 Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs` to start from a populated older schema, verify readiness stays withheld until pending migrations apply in order, and confirm existing club data remains intact; also verify a failed upgrade stays not ready and can recover on retry per US1/AC5, FR-035/043 and T040/T041/T168 (partial)

## Phase 18: Convergence

- [X] T176 CRITICAL: Reconcile live page boundaries in `src/platform/src/Herberger.Platform.ManagementUi/src/components/{usePagedList.ts,DataTable.tsx}` so a row entering or leaving a filter before an already loaded cursor cannot hide another matching row, duplicate it, or make the next page unreachable. Keep refresh requests bounded, retain focus on surviving controls, and add multi-page tests for changed boundaries, overlapping loads and final-page announcements per Constitution VIII, FR-011/015/033 and T157/T166/T174 (contradicts)
- [X] T177 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to measure untested server-backed administrative actions, including removing administrator access, loading and retrying a page, changing a server-backed filter, and opening a Staff Manager's job history. Measure visible acknowledgement and the resulting content or actionable error, not a pre-existing notice, against the 100 ms and 95%-within-1-s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T154/T159 (partial)
- [X] T178 CRITICAL: Replace the fixed six-second wait in `An_outcome_reported_around_a_restart_advances_its_workflow_once` in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs` with an observable completion signal or a controllable reconciliation pass; verify a duplicate outcome still creates exactly one render job and no duplicate artifact after reconciliation against PostgreSQL per Constitution VII, FR-031, US6/AC4 and T146 (contradicts)
- [X] T179 Serialize concurrent retries of the same failed email in `src/platform/src/Herberger.Platform.Persistence/Email/RetryEmailDeliveryCommand.sql` and its command so one retry changes delivery state and owns its receipt, a replay of the accepted operation returns that receipt, and a different losing operation cannot reset an active delivery or acquire a receipt. Add a PostgreSQL integration regression for both identical and distinct operation IDs and keep the Management response contract consistent per FR-038a and T158/T172 (partial)
- [X] T180 Move inline command and query statements in `src/platform/src/Herberger.Platform.Persistence/{Club,Email,Recovery,Staff,Uploads}` into co-located embedded `.sql` resources loaded through `SqlResource`, including bootstrap failure recording, retry status, and background queue operations. Preserve transaction and query behavior and verify with the existing persistence and recovery suites per plan: persistence layout and T016 (contradicts)

## Phase 19: Convergence

- [X] T181 CRITICAL: Keep unconfirmed media deletions and email retries recoverable in `src/platform/src/Herberger.Platform.ManagementUi/src/components/BackgroundOperations.tsx` when their receipts first become visible after the 30-second confirmation window. Retain the original operation ID, give actionable feedback while the result is unknown, and add fake-timer UI regressions that recover progress and final results after reload without repeating either mutation per Constitution VIII, FR-016/026/038a, US2/AC5 and T172 (partial)
- [X] T182 CRITICAL: Expose whether cleanup discovery is still in progress from `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` and its Management OpenAPI contract. Update `BackgroundOperations.tsx` to distinguish discovering related files from removing a known total and verify through live contract and UI tests that clearing the current batch does not look like final completion before later batches are discovered per Constitution VIII, FR-016/026 and T164/T169 (partial)
- [X] T183 Move the key-ring read and write statements in `src/platform/src/Herberger.Platform.Persistence/DataProtection/PostgresXmlRepository.cs` to co-located embedded `.sql` resources loaded through `SqlResource`. Verify that a fresh repository instance against the same PostgreSQL database reads keys written by the previous instance per plan: persistence layout (R12) and T016/T025 (contradicts)

## Phase 20: Convergence

- [X] T184 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/components/BackgroundOperations.tsx` and `src/pages/{Media,Analyses,EmailDeliveries}.tsx` of the same UI project, reconcile the initiating action when the status API confirms a deletion or email retry but the original mutation response stalls. Clear the pending UI and refresh affected rows from the receipt, give actionable feedback if confirmation stays unavailable, and preserve the original operation ID without resubmitting. Add controlled-response UI tests that never settle the mutation response and verify progress and final feedback per Constitution VIII, FR-016/026/038a, US2/AC5 and T172/T181 (contradicts)
- [X] T185 In `src/platform/src/Herberger.Platform.Processing/Media/MediaInspector.cs` and `src/platform/src/Herberger.Platform.Domain/Media/MediaAcceptance.cs`, distinguish the actual container from FFprobe's shared demuxer aliases so an unsupported container such as H.264 in 3GP is rejected with an actionable reason rather than accepted after remuxing. Add media-intake regression coverage using a real 3GP fixture alongside accepted MP4, MOV and MKV fixtures, and verify the rejected upload cannot be analyzed per FR-024/025, US3/AC3 and plan: media limits (R10) (partial)

## Phase 21: Convergence

- [X] T186 CRITICAL: In `src/platform/src/Herberger.Platform.Api/Client/AnalysesEndpoints.cs`, distinguish a video still being inspected from one that has already been rejected. Preserve the documented `409` and standard denial for out-of-scope videos, but direct the authorized coach to the rejection reason and corrective action instead of telling them to wait. Add live Client contract tests for both inspection states per Constitution VIII, FR-017/025 and US3/AC3 (contradicts)
- [X] T187 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`, bound and cancel revocation-settlement status requests so a stalled response cannot stop progress updates. Show actionable feedback on timeout, resume polling without overlapping requests, and add a controlled-response UI regression that reaches the final settlement state after a stalled poll per Constitution VIII, FR-010/016 and T173 (partial)
- [X] T188 Make `src/platform/src/Herberger.Platform.Processing/Media/MediaPreparer.cs` remux the same footage stream that `MediaInspector.cs` validated, excluding attached cover images consistently. Add an intake regression with a cover image before the footage and verify the accepted rendition contains the footage track with the recorded properties per FR-024/025, US3/AC2-3 and T083/T185 (partial)
- [X] T189 Distinguish SMTP message acceptance from connection teardown in `src/platform/src/Herberger.Platform.Email/Dispatch/{MailKitSmtpSender,EmailDispatcher}.cs`. Record a relay-accepted message as sent even when the subsequent disconnect fails, surface the teardown failure diagnostically, and add an SMTP integration regression that drops the connection after accepting the message and verifies no retransmission; retain retries for failures before acceptance per FR-038a, US4/AC6-7, US5/AC2 and T032 (partial)
- [X] T190 Preserve the eligible administrator recipients at the time of final job failure in `src/platform/src/Herberger.Platform.Processing/Jobs/JobCoordinator.cs` and `src/platform/src/Herberger.Platform.Persistence/Staff/JobFailureNotifications*`, keeping delivery fan-out bounded and replay-safe. Add a PostgreSQL integration regression that changes administrator access and notification settings between final failure and successive dispatch batches, including a restart, and verifies that each event-time recipient gets one notification and others get none per FR-038a/038b, US4/AC7 and T144 (partial)

## Phase 22: Convergence

- [X] T191 CRITICAL: Bound and cancel paged requests in `src/platform/src/Herberger.Platform.ManagementUi/src/components/usePagedList.ts` so a stalled live refresh cannot freeze analysis status or Staff job history, and stalled initial or next-page requests expose retry. Preserve existing rows, paging and keyboard focus during transient failures. Add controlled-response UI regressions in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/{Analyses,StaffManagers}.test.tsx` that stall a request and verify actionable feedback followed by fresh data without navigation per Constitution VIII, FR-011/015/016/033 and T174/T176 (contradicts)
- [X] T192 Accept valid QuickTime MOV footage without a `major_brand` tag in `src/platform/src/Herberger.Platform.Processing/Media/MediaInspector.cs`; distinguish it using bounded container evidence rather than accepting the entire shared FFprobe demuxer family. In `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs`, verify that brandless H.264 MOV is accepted with a playable rendition while unsupported containers remain rejected per FR-024/025, US3/AC2–3 and T083/T185 (partial)
- [X] T193 In `src/platform/src/Herberger.Platform.Processing/{Media/MediaSourceRead,Workflows/MediaIntakeWorkflow}.cs`, ensure repeatable inspection or preparation timeouts when the source is available lead to a terminal rejection with a corrective action rather than leaving the video pending indefinitely. Preserve retry and recovery for confirmed object-store interruptions. Add controlled intake regressions in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` for both paths per FR-024/025, US3/AC3 and T084/T153 (partial)
- [X] T194 Prevent a slow SMTP batch from letting later or active sends outlive their leases in `src/platform/src/Herberger.Platform.Email/Dispatch/{EmailDispatcher,MailKitSmtpSender}.cs` and `src/platform/src/Herberger.Platform.Persistence/Email/{ClaimDueEmailsQuery,MarkEmailSentCommand,MarkEmailAttemptFailedCommand}.{cs,sql}`. Make send ownership cover the actual bounded attempt and prevent stale owners from changing delivery state. Add a PostgreSQL regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Email/EmailOutboxTests.cs` with a controlled relay and clock, verifying concurrent dispatch does not duplicate active sends and abandoned work remains recoverable per FR-038a, US4/AC6–7, US5/AC2 and T032/T189 (partial)

## Phase 23: Convergence

- [X] T195 CRITICAL: Bound and cancel session checks in `src/platform/src/Herberger.Platform.ManagementUi/src/session.tsx` so a stalled `/me` on initial load or after sign-in leads to the actionable session-unavailable state in `routes.tsx`, not indefinite loading or a false sign-out. Prevent late responses from overriding newer session state and add controlled-response regressions in `src/platform/src/Herberger.Platform.ManagementUi/src/App.test.tsx` for timeout and successful retry per Constitution VIII, FR-016/017 and T156 (contradicts)
- [X] T196 CRITICAL: Make loading existing coach assignments in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx` cancellable and retryable when any page stalls. Keep saves disabled until the full assignment snapshot is available, preserve selections while paging eligible members, and apply the shared page-load announcements and keyboard focus behavior to that picker. Extend `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/Teams.test.tsx` and `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to cover a stalled later page, recovery without losing assignments, and visible picker acknowledgement per Constitution VIII/IX, FR-008/015/016 and T132/T166/T177/T191 (contradicts)
- [X] T197 Reclaim orphaned local playback-rendition scratch files after abrupt Platform termination in `src/platform/src/Herberger.Platform.Processing/Media/MediaPreparer.cs` and the Platform startup path. Keep cleanup bounded and avoid removing files owned by active preparation; add a restart regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs` that verifies orphan removal and successful resumed intake per FR-024/027, plan: bounded work and T083/T167 (partial)

## Phase 24: Convergence

- [X] T198 CRITICAL: Bound Management mutation requests in `src/platform/src/Herberger.Platform.ManagementUi/src/api/client.ts` and clear the pending feedback in `src/components/useAction.ts` when a response stalls. Give actionable feedback that distinguishes an unconfirmed result from a known failure, reconcile against current state where available, and never replay a mutation automatically. Preserve receipt-based recovery for deletions and email retries and add controlled-response regressions for a stalled sign-out and a team edit whose response never arrives per Constitution VIII, FR-016/017, US2/AC5 and T184/T195 (contradicts)
- [X] T199 CRITICAL: Translate untrusted Staff failure details into safe, actionable reasons before displaying them in Management job history or sending job-failure mail. Update the failure-reason path from `JobAttempt.cs` through `StaffManagersEndpoints.cs` and `JobCoordinator.cs`, preserve the unmet-resource reason and idempotent Staff outcome replay, and test that synthetic internal diagnostics do not appear in administrator-facing responses or email per Constitution VIII, FR-017/028a/038a and T099/T102 (contradicts)
- [X] T200 Route failed Management sign-in and Client token issuance and refresh through the existing access-denial audit in `src/platform/src/Herberger.Platform.Api/{Management,Client}/AuthEndpoints.cs`. Keep the same public denial responses, record only the route template and safe audit fields, and extend `AccessDenialRecordingTests.cs` to verify one event per denial with no submitted credentials or tokens per FR-005 and T029/T065/T079 (partial)
- [X] T201 Extend `src/platform/src/Herberger.Platform.Processing/Media/MediaScratchCleanup.cs` to revisit fresh orphaned `.pending` rendition files after the startup grace period in bounded, cancellable passes, while retaining the exclusive ownership check for active files. Add a controlled-time restart regression in `MediaIntakeTests.cs` covering a fresh orphan and a file still owned by active preparation per FR-024/027, plan: bounded work and T197 (partial)

## Phase 25: Convergence

- [X] T202 CRITICAL: Show actionable save errors inside the open rename and coach-assignment dialogs in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`, including stale-version conflicts and retryable failures that are not tied to a field. Announce the error without moving focus outside the dialog, and let administrators recover without silently losing edits. Extend `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/Teams.test.tsx` and `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts` to verify in-dialog feedback and keyboard recovery per Constitution VIII, FR-015/016/017 and T068/T196 (contradicts)
- [X] T203 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/api/client.ts`, classify mutation transport failures without a definitive response as unconfirmed, including a failed read of a successful response body. Preserve definitive API rejections and the existing receipt-based recovery, and use current-state checks for team edits and sign-out rather than automatically replaying the mutation. Extend `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/Teams.test.tsx` and `src/platform/src/Herberger.Platform.ManagementUi/src/App.test.tsx` with lost-response regressions that verify reconciliation and actionable feedback per Constitution VIII, FR-016/017, US2/AC5 and T184/T198 (contradicts)
- [X] T204 CRITICAL: Reconcile locally inserted rows with subsequent server pages in `src/platform/src/Herberger.Platform.ManagementUi/src/components/usePagedList.ts` and its `src/pages/{Members,Teams,StaffManagers}.tsx` callers, independently of live polling. Keep one actionable row per record when an invitation, team, or registration later appears in its authoritative page; preserve the server cursor and keyboard focus. Add component regressions in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/` covering an inserted row that reappears on a later page with more records still reachable per Constitution VIII, FR-008/009/010/015 and T068/T157/T176 (contradicts)

## Phase 26: Convergence

- [X] T205 CRITICAL: Restore keyboard focus when a successful archive, revocation, or deletion removes or disables the control that opened a modal. Update `src/platform/src/Herberger.Platform.ManagementUi/src/components/Dialog.tsx` and affected confirmation callers to focus a surviving row control or a logical list landmark when the opener is unavailable; preserve normal focus return on cancel. Extend `e2e/administration.spec.ts` in the UI project to verify that keyboard users can continue from the resulting focus location per Constitution VIII, FR-015, US2/AC6 and T068/T166 (contradicts)
- [X] T206 CRITICAL: Make destructive confirmation state belong to the submitted action in `src/platform/src/Herberger.Platform.ManagementUi/src/components/Dialog.tsx` and its archive, revocation and deletion callers. Prevent a pending confirmation from being dismissed as though the mutation were cancelled or from having its completion close a newer confirmation; preserve pending and final feedback and existing media receipt tracking. Add controlled-response UI coverage for Cancel and Escape during a request and for completion without a second submission per Constitution VIII, FR-016/017, US2/AC5 and T068/T184/T198 (contradicts)
- [X] T207 CRITICAL: Treat ambiguous reverse-proxy failures such as 502 and 504 as unconfirmed mutation outcomes in `src/platform/src/Herberger.Platform.ManagementUi/src/api/client.ts`. Use existing current-state reconciliation for team edits and sign-out, keep confirmed Platform rejections and receipt-based operations distinct, and never replay the mutation automatically. Add UI regressions in `src/pages/__tests__/Teams.test.tsx` and `src/App.test.tsx` of the UI project for a committed mutation whose response is replaced by a gateway failure per Constitution VIII, FR-016/017, US2/AC5 and T198/T203 (contradicts)
- [X] T208 Extend the PostgreSQL-backed restart matrix in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs` to include an already-rendering analysis and terminal failed and withdrawn analyses. Compare their stage and results across the restart, verify the claimed renderer can continue within the existing recovery budget, and confirm terminal work stays terminal without duplicate jobs or artifacts per SC-004, FR-027/031, US6/AC1-2 and T116/T146 (partial)
- [X] T209 Require verifiable positive duration and dimensions before accepting footage in `src/platform/src/Herberger.Platform.Domain/Media/MediaAcceptance.cs` and its `Herberger.Platform.Processing` inspection path. Reject uploads with actionable feedback when these properties cannot be determined, rather than treating unknown values as within the configured limits. Add unit coverage for missing and nonpositive properties and an intake regression showing unverifiable footage cannot become available for analysis per FR-024/025, US3/AC2-3, plan: media limits (R10) and T083/T084 (partial)

## Phase 27: Convergence

- [X] T210 CRITICAL: Restore focus when conditionally mounted Management dialogs close in `src/platform/src/Herberger.Platform.ManagementUi/src/components/Dialog.tsx` and `src/pages/{Teams,StaffManagers}.tsx` of the same project. Return focus to the connected opener or a logical fallback after team rename or coach assignment and after closing the Staff Manager job history or one-time secret dialog. Add Chromium keyboard regressions in `e2e/administration.spec.ts` for close, Escape and successful save per Constitution VIII, FR-015, US2/AC6 and T205 (contradicts)
- [X] T211 CRITICAL: Keep a pending rename or coach-assignment save bound to its editor in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`. Prevent Cancel and Escape from presenting an in-flight save as cancelled and prevent any stale completion from closing another editor or discarding its draft. Preserve in-dialog feedback and current-state reconciliation. Add controlled-response tests in `src/pages/__tests__/Teams.test.tsx` of the same project for both save paths per Constitution VIII, FR-016/017, US2/AC5 and T202/T203/T206 (contradicts)
- [X] T212 CRITICAL: Isolate pending member actions in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx` so a grant, removal, revocation or reinvitation cannot clear another action's acknowledgement or allow repeat submission against its pre-change row. Cover overlapping row interactions and a delayed response in `src/pages/__tests__/Members.test.tsx` of the same project, asserting visible pending and final states per Constitution VIII/IX, FR-008/016 and US2/AC5 (contradicts)
- [X] T213 CRITICAL: Reconcile unconfirmed administrator-access changes, revocations and reinvitations with authoritative member state in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx`. Use a bounded state check, refresh the row and its version, and offer an actionable retry of the check if unavailable without automatically replaying the mutation or claiming it succeeded without evidence. Add controlled-response regressions in `src/pages/__tests__/Members.test.tsx` of the same project for a lost response after commit and for an unavailable check per Constitution VIII, FR-008/016/017, US2/AC5 and T203/T207 (contradicts)

## Phase 28: Convergence

- [X] T214 CRITICAL: Bound Staff outcome requests and artifact validation in `src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs` so a failed outcome cannot trigger a database read for every caller-supplied upload ID. Document the accepted output cardinality in `src/shared/platform-api/staff.v1.openapi.yaml`, validate only the upload metadata needed for a first outcome, and extend `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobOutcomeContractTests.cs` to verify oversized reports do not settle attempts or disturb stored outcome replay per Constitution IX, plan: bounded work, FR-021/028a/031 and T137 (contradicts)
- [X] T215 CRITICAL: Preserve keyboard focus in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx` when reinvitation replaces its row action or an unconfirmed change replaces the focused action with Check current member. Focus the relevant new control or a logical fallback without stealing focus after the user moves away. Extend `src/pages/__tests__/Members.test.tsx` and `e2e/administration.spec.ts` in the same project to verify keyboard continuation per Constitution VIII, FR-015, US2/AC6 and T205/T212/T213 (contradicts)
- [X] T216 CRITICAL: Reconcile unconfirmed Staff Manager revocations in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx` using a bounded read of the registration's status. Do not depend on reloading the first page or replay the revocation. Refresh the affected row, resume attempt-settlement feedback when revocation is confirmed, and provide a retry for an unavailable check. Add controlled-response tests in `src/pages/__tests__/StaffManagers.test.tsx` of the same project for a lost response on a later page and a failed status check per Constitution VIII, FR-010/016/017 and T173/T187/T203 (partial)
- [X] T217 Record the write-time inactive-Manager claim denial from `src/platform/src/Herberger.Platform.Api/Staff/ManagerEndpoints.cs` through the existing denial audit. Preserve the documented `401`, give the caller a safe next step, and add a PostgreSQL integration regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ManagerRevocationTests.cs` that revokes a Manager between authentication and the claim transaction and verifies exactly one audit entry and no new attempt per FR-005/028, US5/AC2 and T029/T148/T160 (partial)

## Phase 29: Convergence

- [X] T218 CRITICAL: Reconcile unconfirmed Staff Manager creation in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx` and `src/platform/src/Herberger.Platform.Api/Management/StaffManagersEndpoints.cs`. Let administrators check the exact submitted registration with a bounded, retryable status request; if it committed but the one-time secret was not received, identify the registration and guide them to revoke and replace it without exposing the secret again or automatically resubmitting. Update the Management contract and add live contract and controlled-response UI tests for a lost response after commit and an unavailable check per Constitution VIII, FR-010/016/017, US2/AC5 and T102/T198/T216 (partial)
- [X] T219 CRITICAL: Bound coach-roster replacement requests in `src/platform/src/Herberger.Platform.Api/Management/TeamsEndpoints.cs` before passing member IDs to `src/platform/src/Herberger.Platform.Persistence/Teams/SetTeamCoachesCommand.cs`. Document the supported request size and maximum item count in the Management contract, preserve atomic replacement and the planned 500-member scale, and test that an oversized request leaves the roster and version unchanged while a roster at the supported limit can be updated per Constitution IX, plan: bounded work and scale, FR-008/016 and T023/T130 (contradicts)
- [X] T220 Record Management antiforgery denials from `src/platform/src/Herberger.Platform.Api/Authentication/ManagementCookieSetup.cs` through the existing access-denial audit. Preserve the public `403`, never record cookie or header values, and extend the PostgreSQL-backed antiforgery regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/TeamsEndpointsTests.cs` to verify one audit entry and no mutation per FR-005 and T026/T029 (partial)

## Phase 30: Convergence

- [X] T221 CRITICAL: Reconcile unconfirmed member invitations and team creation in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Members,Teams}.tsx` against authoritative state with a bounded, retryable check tied to the original submission. Preserve the draft when the result is unknown, do not mistake a pre-existing record for a confirmed creation, and never replay the POST automatically. Add controlled-response tests in the existing `src/pages/__tests__/{Members,Teams}.test.tsx` files for a response lost after commit and for an unavailable check per Constitution VIII, FR-008/009/016/017, US2/AC5 and T198/T213/T218 (partial)
- [X] T222 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/SignIn.tsx` and `src/session.tsx` of the same project, check the current session after an unconfirmed sign-in response. Continue to the requested page only if the session is confirmed, preserve the no-permission route for coaches, and offer a retryable session check when confirmation is unavailable without reposting credentials. Extend `src/App.test.tsx` to cover a lost successful response, an unavailable check and a definitive authentication rejection per Constitution VIII, FR-016/017, US2/AC4–5 and T156/T195/T203 (partial)
- [X] T223 CRITICAL: Reconcile an unconfirmed notification preference save in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Settings.tsx` with a bounded `/me` check. Distinguish the submitted, saved and still-unconfirmed values, preserve any newer draft, and let administrators retry the check without issuing another PATCH. Add controlled-response component tests for a committed save with a lost response and for an unavailable check followed by recovery per Constitution VIII, FR-016/017/038b, US2/AC5 and T070/T198 (contradicts)
- [X] T224 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{ActivateInvitation,Recovery,PasswordForm}.tsx`, give a specific next step when activation or password reset may have completed but its response was lost: guide the member to try signing in with the submitted password before requesting another link. Do not replay the one-time submission or claim success without evidence. On confirmed completion, move focus from the removed form to the sign-in continuation if the user is still in the form. Extend the existing activation and recovery component tests for a lost response and add keyboard coverage for confirmed completion per Constitution VIII, FR-015/016/017, US2/AC1/5–6 and T069/T198 (contradicts)

## Phase 31: Convergence

- [X] T225 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Recovery.tsx`, give members an account-neutral next step when a reset-link request is unconfirmed: check their inbox before explicitly requesting another link, without asserting that an account exists or that mail was queued. Do not replay the POST automatically. When the accepted state removes the focused form, move focus to its sign-in continuation without stealing focus from elsewhere. Extend `src/pages/__tests__/Recovery.test.tsx` in the same project to cover the lost response, the single submission and keyboard continuation per Constitution VIII, FR-015/016/017/038 and T069/T152/T198/T224 (contradicts)
- [X] T226 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Settings.tsx`, give administrators a way out when a bounded check returns a saved notification preference that still differs from an unconfirmed submission. Allow them to explicitly accept the checked value as the current baseline and resume editing or saving, preserving any newer draft and without automatically issuing a PATCH or claiming the original save succeeded. Extend `src/pages/__tests__/Settings.test.tsx` in the same project with a persistently different saved value and a deliberate subsequent save per Constitution VIII, FR-016/017/038b, US2/AC5 and T223 (contradicts)
- [X] T227 CRITICAL: Preserve keyboard focus in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/EmailDeliveries.tsx` when a queued retry removes the focused Retry control or filters out its row. Move focus to a logical surviving control or list landmark only if the retry displaced it, and preserve receipt-based progress and final feedback. Extend `e2e/administration.spec.ts` in the same project to verify keyboard continuation from the failed-deliveries filter and that the update does not steal focus after the user moves away per Constitution VIII, FR-015/038a, US2/AC6 and T158/T184/T205 (contradicts)
- [X] T228 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx` and its `src/components/Dialog.tsx` integration, keep an unconfirmed archive recoverable inside its confirmation dialog. Check the exact team's current state with a bounded, retryable read before another archive submission is enabled. Show status and errors inside the dialog, close with normal focus recovery if the team is confirmed archived, and require explicit confirmation with the refreshed version if the team is still active. Extend `src/pages/__tests__/Teams.test.tsx` in the same project to cover a committed archive with a lost response and an unavailable status check, without automatically replaying the POST per Constitution VIII, FR-009/015/016/017, US2/AC5–6 and T202/T205/T206 (contradicts)

## Phase 32: Convergence

- [X] T229 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/components/useCreation.ts` and `src/pages/{Members,Teams,StaffManagers}.tsx` of the same project, let administrators recover when a lost invitation, team creation or Staff Manager registration request never commits. Distinguish a successful check that did not find the submitted ID from an unavailable check, allow an explicit retry with the original ID and submitted values after a not-found result, and reconcile a conflict by checking that ID again. Preserve the draft and keyboard focus, never replay automatically, and never reissue an existing Staff Manager secret. Add controlled-response UI regressions for a dropped request and a late original commit per Constitution VIII, FR-008/009/010/015/016/017, US2/AC5–6 and T218/T221 (contradicts)
- [X] T230 CRITICAL: Provide administrator-only, by-ID reads in `src/platform/src/Herberger.Platform.Api/Management/{MembersEndpoints,TeamsEndpoints}.cs` and document and verify them in the Management OpenAPI contract and live contract suite. Make member and team creation, member-access changes, team edits and archive reconciliation use these reads instead of scanning from the first collection page in the Management UI. Verify that a record from a later page can be recovered with one bounded record lookup, with separate coach-assignment paging where needed, and that created-resource locations resolve per Constitution VIII, FR-008/009/016/017/041 and T213/T221/T228 (partial)
- [X] T231 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to measure user-initiated reconciliation checks introduced since the last timing expansion, including member and team changes, registration or revocation of a Staff Manager, and notification settings. Exercise visible acknowledgement, checked results and actionable unavailable feedback rather than matching a pre-existing notice; enforce the existing 100 ms acknowledgement and 95% within 1 s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T154/T177/T213/T216/T218/T221/T223/T228 (partial)

## Phase 33: Convergence

- [X] T232 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/components/{useCreation.ts,CreationButtons.tsx}`, surface a definitive creation rejection when an explicit retry conflicts and a successful by-ID check still finds no record. Let administrators recover from a conflicting team name or member email without leaving the page or losing the draft, and preserve the original identity and recovery path while the check is unavailable or finds a late commit. Extend `src/pages/__tests__/{Members,Teams}.test.tsx` in the same project to cover correction and deliberate resubmission without automatic replay per Constitution VIII, FR-008/009/016/017, US2/AC5 and T229/T230 (contradicts)
- [X] T233 CRITICAL: Keep keyboard focus inside the coach-assignment editor in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx` when its loading, failure and loaded states replace the focused Cancel or Retry assignments control. Keep a stable control or move focus to a logical editor target only when displaced, and add a controlled-response Chromium regression in `e2e/administration.spec.ts` in the same project for initial loading and a failed load followed by retry per Constitution VIII, FR-015, US2/AC6 and T196/T210 (contradicts)
- [X] T234 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`, bind the paged coach roster used for initial editing and lost-save reconciliation to a consistent team version. If another administrator changes assignments between pages, do not enable saving from the mixed snapshot or report a save as confirmed; retry or surface an actionable conflict while preserving any draft. Keep the reads bounded and add controlled-response regressions in `src/pages/__tests__/Teams.test.tsx` in the same project for a mid-pagination roster replacement and eventual recovery per Constitution VIII, FR-008/016/017, US2/AC2/5 and T196/T203/T230 (contradicts)
- [X] T235 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to measure the explicit Retry invitation, Retry team creation and Retry registration actions after a confirmed by-ID miss. Measure the retry's own visible pending and final states, including the conflict-to-check transition when the original request committed late, and enforce the existing 100 ms acknowledgement and 95% within 1 s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T229/T231 (partial)

## Phase 34: Convergence

- [X] T236 CRITICAL: Make the versioned Management coach-roster snapshot and conditional save account for member revocation and reinvitation, not just direct assignment changes. Align `src/platform/src/Herberger.Platform.Persistence/Teams/ListTeamCoachesQuery.sql` and the member status commands with the consistency check in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`. Keep roster reads bounded and preserve unsaved edits. Add PostgreSQL and UI regressions in `TeamsEndpointsTests.cs` and `Teams.test.tsx` that change eligibility between pages or before a save and verify that a mixed or stale roster is neither accepted nor used to confirm a lost save per Constitution VIII, FR-008/016/017, US2/AC2/5 and T234 (contradicts)
- [X] T237 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/components/BackgroundOperations.tsx` and its `Media`, `Analyses` and `EmailDeliveries` callers, distinguish a missing deletion or retry receipt from an unavailable status check. Give administrators a way to deliberately retry a submission that never committed without getting stuck behind the tracked operation. Keep the original operation ID, reconcile a late commit without starting duplicate cleanup or sending another email, and never replay automatically. Add controlled-response UI regressions for a dropped request and a late receipt after reload per Constitution VIII, FR-016/026/038a, US2/AC5 and T172/T179/T181/T184 (partial)
- [X] T238 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to time the coach-assignment editor's Retry assignments action after a failed roster load. Measure the retry's own visible acknowledgement and the loaded roster or a fresh actionable error, not an existing notice; enforce the existing 100 ms acknowledgement and 95% within 1 s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T196/T233 (partial)

## Phase 35: Convergence

- [X] T239 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/components/BackgroundOperations.tsx` and its `Media`, `Analyses` and `EmailDeliveries` callers, reconcile a deliberate retry rejected with 404, 409 or 412 against both the original receipt and the current target state. Recover a late receipt, but stop offering retries when a bounded check confirms the target was removed or the delivery is no longer retryable and the receipt is absent. Refresh the affected list and show a dismissible result without attributing another administrator's action to this submission or automatically replaying it. Add controlled-response UI regressions for a competing deletion or email retry as well as a late original receipt per Constitution VIII, FR-016/017/026/038a, US2/AC5 and T237 (partial)
- [X] T240 CRITICAL: Keep keyboard focus in a logical location when Dismiss removes a completed media deletion or email retry result in `src/platform/src/Herberger.Platform.ManagementUi/src/components/BackgroundOperations.tsx`. Move focus to the next available result control or the current page heading when the final result is removed, without taking focus from an unrelated control. Add Chromium keyboard coverage in `e2e/administration.spec.ts` for dismissing one of multiple results and the last result per Constitution VIII, FR-015, US2/AC6 and T205/T227 (contradicts)
- [X] T241 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to time deliberate video deletion, artifact deletion and email retry resubmissions after a receipt check confirms a miss. Measure each resubmission's own visible pending and final states, including reconciliation when the original submission commits late, rather than reusing notices from the first submission. Enforce the existing 100 ms acknowledgement and 95% within 1 s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T237/T238 (partial)

## Phase 36: Convergence

- [X] T242 CRITICAL: Update `src/platform/actions/test/performance.sh` to start the long-running Compose initialization supervisor without waiting for it to exit. Bound the wait for the deliberately failed migration and the subsequent healthy retry, following `ComposeStampSmokeTests.cs`; verify that the stamp rejects requests before readiness, then runs both k6 scripts and the memory check, and cleans up on success or failure. Keep the check runnable through the Platform test action per Constitution IX, FR-043, SC-005/006 and T123/T168 (contradicts)
- [X] T243 CRITICAL: Preserve keyboard focus when a live refresh in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Analyses.tsx` removes a focused artifact action because its analysis leaves the active stage filter. Use `src/components/DataTable.tsx` in the same project to restore focus to a logical surviving control, table landmark or empty state, without stealing focus after the user moves away. Add a controlled-response Chromium regression in `e2e/administration.spec.ts` covering a disappearing row and a surviving focused control per Constitution VIII, FR-015, US2/AC6 and T174/T176 (contradicts)
- [X] T244 Reconcile a replaced multipart part when S3 accepts it but the corresponding PostgreSQL write in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` is cancelled or fails. Ensure the resume response or a documented, actionable completion conflict lets the authorized caller identify and resend the affected part, without publishing incomplete media. Add a real RustFS and PostgreSQL regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` for the interrupted replacement and successful completion after retry per FR-017/019, US3/AC2 and T073/T081 (partial)

## Phase 37: Convergence

- [X] T245 CRITICAL: Preserve keyboard focus and announce progress and the final result when retrying a failed first-page load in `src/platform/src/Herberger.Platform.ManagementUi/src/components/{DataTable,PageContinuation}.tsx` and the eligible-member picker in `src/pages/Teams.tsx` of the same project. Keep the retry control focusable while the request is pending or move focus to a logical target only when displaced; preserve selected coaches and existing next-page retry behavior. Add controlled-response Chromium tests for success, an empty result and repeat failure, including when focus has moved elsewhere, per Constitution VIII, FR-008/015/016/017, US2/AC5–6 and T132/T166/T191/T196 (contradicts)
- [X] T246 CRITICAL: Keep an unconfirmed sign-out tied to its bounded session checks in `src/platform/src/Herberger.Platform.ManagementUi/src/session.tsx` and `src/routes.tsx` of the same project. If the initial check is unavailable, keep the sign-out context through explicit check retries. When a later check confirms a signed-out session, show the existing sign-out confirmation; when it confirms a live session, explain that the member is still signed in and can explicitly try signing out again. Neither check may replay the sign-out POST. Extend `src/App.test.tsx` with both recovery outcomes and verify that a coach remains on the no-permission route when still signed in per Constitution VIII, FR-016/017, US2/AC4–5 and T156/T195/T203 (partial)
- [X] T247 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` after T245–T246 to time first-page list retries, first-page eligible-member retries and explicit session-check retries. Use controlled responses to measure each retry's own visible pending and fresh final states, including an unavailable check, rather than the preceding error notice. Enforce the existing 100 ms acknowledgement and 95% within 1 s budgets per Constitution IX, FR-016, US2/AC5, SC-006 and T177/T196/T231 (partial)

## Phase 38: Convergence

- [X] T248 CRITICAL: Preserve keyboard focus across same-route session view changes in `src/platform/src/Herberger.Platform.ManagementUi/src/{AppShell,routes}.tsx` and the shared session-retry view. When an unconfirmed sign-out replaces the focused control with the unavailable view, or retry restores administration or the no-permission view, move focus to a logical heading or control only if the update displaced it. Add keyboard Playwright regressions for both restored views and verify that a repeated failure keeps the retry control usable without replaying sign-out per Constitution VIII, FR-015, US2/AC6 and T246 (contradicts)
- [X] T249 CRITICAL: Declare the supported conditional request headers and their response semantics for Client video and artifact streams and Staff job inputs in `src/shared/platform-api/{client,staff}.v1.openapi.yaml`. Document Staff `HEAD` conditional, unsatisfiable-range and dependency-failure statuses and applicable response headers without changing authorization. Extend live contract coverage for conditional, range-error and unavailable responses, including bodyless `HEAD`, per Constitution VII, FR-006/023/041, SC-009 and T075/T082/T155 (partial)
- [X] T250 CRITICAL: In `src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs`, stop describing a missing playback rendition as a zero-byte job input. Return a retryable dependency problem from `GET /job` when the rendition metadata cannot be obtained, document that response in `src/shared/platform-api/staff.v1.openapi.yaml`, and verify against PostgreSQL and RustFS that the same authorized claim can describe its input once storage recovers without changing the standard credential denials per Constitution VI, FR-023/039, the dependency-outage edge case and T089/T101 (contradicts)

## Phase 39: Convergence

- [X] T251 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/{session.tsx,pages/Settings.tsx}`, bind notification preference updates to the session that initiated the save or status check. Do not let a late settings response cancel an authoritative sign-out check, restore a signed-out session, overwrite a newer session, or show a stale success notice. Add controlled-response regressions in `src/App.test.tsx` in the same project for a settings response arriving during sign-out confirmation and after confirmed sign-out, while preserving normal same-session saves per Constitution VIII, FR-016/017/038b, US2/AC5 and T195/T223/T246 (contradicts)
- [X] T252 CRITICAL: In `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Settings.tsx`, restore keyboard focus to the enabled Save settings button when a successful Check saved preference action removes its focused control. Keep focus on the check when the result is unavailable or still differs, and do not move focus if the user has already moved elsewhere. Add controlled-response keyboard coverage in `e2e/administration.spec.ts` in the same project per Constitution VIII, FR-015, US2/AC6 and T223/T226 (contradicts)
- [X] T253 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to time the original sign-in and sign-out actions when their responses are unconfirmed, and the explicit session check retry from the sign-in view. Use controlled responses to measure each action's own visible pending and fresh final states when the check is unavailable and when it resolves, enforce the existing 100 ms acknowledgement and 95% within 1 s budgets, and verify that a status retry does not resend credentials or replay sign-out per Constitution IX, FR-016, US2/AC5, SC-006 and T222/T246/T247 (partial)
- [X] T254 CRITICAL: Make the stale-rename and coach-save keyboard regression in `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts` deterministic. In the full suite it timed out waiting for the Password field after the initial session check replaced the sign-in form with Session unavailable, but it passed in isolation. Give this dialog-specific test a deterministic session setup or resolve the session setup race without extending the timeout, retrying the whole test, or removing the separate real sign-in keyboard coverage. Verify the test both in isolation and in the full browser suite per Constitution VII, FR-015, US2/AC6 and T059/T127/T202/T211 (partial)

## Phase 40: Convergence

- [X] T255 CRITICAL: Preserve keyboard focus when checking a recovered Staff Manager registration in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`. Keep the check focusable while pending and after an unavailable result; if confirmed revocation removes it, focus a logical surviving control only when the check displaced focus. Add a controlled-response keyboard regression in `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts` covering unavailable and confirmed results and movement to another control during the check per Constitution VIII, FR-010/015/016, US2/AC5-6 and T205/T216/T218 (contradicts)
- [X] T256 CRITICAL: Bound the visible pending state of the one-time secret copy in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx`. If the browser does not settle the write, tell the administrator the copy could not be confirmed and offer manual copying; do not launch a second write while the first is outstanding or announce a stale result or the secret. Add a controlled-promise regression in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/StaffManagers.test.tsx` covering a stalled write and late settlement per Constitution VIII, FR-016/017, US2/AC5 and T165 (contradicts)
- [X] T257 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to time Use checked preference after a saved preference differs from an unconfirmed submission. Measure the action's own visible feedback and fresh final state against the existing 100 ms acknowledgement and 95% within 1 s budgets; verify that accepting the checked baseline preserves the draft and does not send another PATCH per Constitution IX, FR-016/038b, US2/AC5, SC-006 and T226/T231 (partial)

## Phase 41: Convergence

- [X] T258 CRITICAL: Revalidate the active coaching assignment and unarchived team in the Client match create and update transactions in `src/platform/src/Herberger.Platform.Api/Client/TeamsMatchesEndpoints.cs` and `src/platform/src/Herberger.Platform.Persistence/Matches/{CreateMatchCommand,UpdateMatchCommand}.{cs,sql}`. Serialize the authorization decision with roster changes and team archive; return and audit the existing standard denial when access is lost, and preserve the conditional-write conflict for a still-authorized coach. Add a PostgreSQL-backed regression for access changing before the write per Constitution II, FR-003/004/005/018 and T080/T085 (contradicts)
- [X] T259 CRITICAL: Recheck the coach's authorization to the owning match at Client video upload completion in `src/platform/src/Herberger.Platform.Api/{Client/VideosEndpoints,Uploads/UploadSessionService}.cs` and `src/platform/src/Herberger.Platform.Persistence/Videos/CreateVideoCommand.{cs,sql}`. Prevent publication and intake if the roster or archive state has changed, audit the standard denial, and keep reconciliation able to reclaim any object already completed in storage. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` with a PostgreSQL and RustFS regression that coordinates the access change with completion per Constitution II, FR-003/004/005/019, US3/AC2/5 and T073/T081 (contradicts)
- [X] T260 CRITICAL: Make the existing-bucket bootstrap in `src/platform/src/Herberger.Platform.Storage/ObjectStore.cs` establish that the bucket and media reads are private using supported S3 controls; removing a bucket policy alone is not sufficient on a store that also supports ACLs. Fail initialization with the existing object-store diagnostic if privacy cannot be established, and preserve repeat initialization on private RustFS storage without changing club data. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/InitializationTests.cs` and document the validation in `src/platform/deploy/workload/README.md` per Constitution II/III, FR-022/035/036 and T019/T040/T047 (contradicts)
- [X] T261 CRITICAL: Extend `src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts` to time Check recovered registration on its recovery panel, not just Check registration on the normal list row. Use controlled unavailable and confirmed responses to measure the action's own visible pending and fresh final feedback against the existing 100 ms acknowledgement and 95% within 1 s budgets; verify that checking does not replay revocation per Constitution IX, FR-016, US2/AC5, SC-006 and T231/T255 (partial)

## Phase 42: Convergence

- [X] T262 CRITICAL: Revalidate the active coaching assignment and unarchived team inside `src/platform/src/Herberger.Platform.Persistence/Matches/ArchiveMatchCommand.{cs,sql}` before archiving a match or withdrawing its analyses. Serialize the decision with roster changes, member revocation and team archive; return and audit the existing standard denial when access is lost and preserve idempotent archive for an authorized coach. Add a PostgreSQL-backed regression in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Authorization/CoachingWriteTests.cs` per Constitution II, FR-003/004/005/018 and T080/T085/T112/T258 (contradicts)
- [X] T263 CRITICAL: Revalidate active membership and the coaching assignment in `src/platform/src/Herberger.Platform.Persistence/Analyses/CreateAnalysisCommand.{cs,sql}` after acquiring the coaching write locks and before inserting an analysis. Preserve the accepted-video and archive checks and the existing audited standard denial in `src/platform/src/Herberger.Platform.Api/Client/AnalysesEndpoints.cs`. Add a PostgreSQL-backed regression proving that loss of access before the write creates neither an analysis nor a detection job per Constitution II, FR-003/004/005/020, US4/AC1 and T110/T114/T258 (contradicts)
- [X] T264 CRITICAL: Revalidate the active coach and current access to the owning match in the Client upload creation, part-recording and cancellation transactions in `src/platform/src/Herberger.Platform.Api/{Client/VideosEndpoints,Uploads/UploadSessionService}.cs`. Return and audit the existing standard denial on lost access, preserve Staff-specific claim authorization and completion checks, and keep reconciliation able to reclaim uncommitted storage work. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` with PostgreSQL and RustFS regressions for access changing before those writes per Constitution II, FR-003/004/005/019, US3/AC2/5 and T073/T081/T244/T259 (contradicts)

## Phase 43: Convergence

- [X] T265 CRITICAL: Revalidate the caller's active membership and credential in the notification-preference write in `src/platform/src/Herberger.Platform.Persistence/Members/SetNotificationSettingCommand.{cs,sql}`; also require current administrator access for the Management route. In `src/platform/src/Herberger.Platform.Api/{Client,Management}/MeEndpoints.cs`, return and audit the existing denial instead of a success response when authorization changes before the write. Add PostgreSQL-backed regressions for a revoked member and a demoted administrator, preserving Client preference updates for active non-administrators per Constitution II, FR-003/005/038b/042 and T067/T079 (contradicts)
- [X] T266 CRITICAL: Announce pending progress for Management row actions whose fixed accessible labels mask the changing button text in `src/platform/src/Herberger.Platform.ManagementUi/src/components/PendingButton.tsx` and its `src/pages/{Members,StaffManagers,EmailDeliveries}.tsx` callers. Preserve the affected member, registration or recipient context, keyboard focus and final notices. Add controlled-response UI regressions that verify progress is exposed to assistive technology for a stalled row action and clears when its result arrives per Constitution VIII, FR-015/016, US2/AC5-6 and T212/T216/T227 (contradicts)

## Phase 44: Convergence

- [X] T267 CRITICAL: Require HTTPS on the caller-facing Aspire Platform API and Vite Management Web UI in `src/platform/src/Herberger.Platform.AppHost/Program.cs`, `src/platform/src/Herberger.Platform.Api/Hosting/TlsAndForwardedHeaders.cs` and `src/platform/src/Herberger.Platform.ManagementUi/vite.config.ts`. Preserve the one-command start and secure cookie flow, and keep any HTTP health probe from serving application requests. Update the AppHost runbook and extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/LocalDevelopment/AppHostSmokeTests.cs` to verify direct and proxied HTTPS and that cleartext application requests are not served per Constitution II, FR-002/040, US7/AC1-2 and T049/T119/T120 (contradicts)
- [X] T268 CRITICAL: In the `ArchiveDialog` in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`, handle the Platform's documented `409` archive conflict by checking the exact team inside the dialog. If it is already archived, refresh the row and close with normal focus recovery; if still active, show the latest team and require explicit confirmation with its refreshed version before another POST. Extend `src/pages/__tests__/Teams.test.tsx` and `e2e/performance.spec.ts` in the same project to cover the stale-version response, in-dialog feedback and bounded check without automatically replaying the mutation per Constitution VIII/IX, FR-009/015/016/017, US2/AC2/5-6 and T228/T231 (contradicts)
- [X] T269 CRITICAL: In `src/platform/src/Herberger.Platform.Api/Problems/{ProblemTypes,ProblemMapping}.cs` and the Client, Staff and Management OpenAPI documents, describe unsupported request content types as an actionable `415` problem rather than an unexpected server failure. Cover framework-bound JSON requests and the explicit content-type check in `src/platform/src/Herberger.Platform.Api/Management/TeamsEndpoints.cs`; add live contract regressions verifying the status, schema and corrective detail and that the rejected request does not mutate state per Constitution VI/VII/VIII, FR-006/017/041, SC-009 and T028/T037/T219 (contradicts)

## Phase 45: Convergence

- [X] T270 CRITICAL: Align visible and accessible retry labels in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Media,Analyses,EmailDeliveries}.tsx`. When a missing receipt enables an explicit retry, include the exact visible action wording in its accessible name and retain the video, artifact or recipient context. Extend the controlled-response cases in `e2e/performance.spec.ts` and the affected page tests in the same project to verify that the visible wording identifies the retry control after the receipt check, without changing the retry behavior per Constitution VIII, FR-015, US2/AC6, SC-007 and T237/T241/T266 (contradicts)
- [ ] T271 CRITICAL: Expose meaningful changes in receipt-check and media cleanup progress to assistive technology in `src/platform/src/Herberger.Platform.ManagementUi/src/components/BackgroundOperations.tsx`. Announce the affected item, discovery and removal progress without repeating unchanged poll results or duplicating final notices. Extend `src/pages/__tests__/Media.test.tsx` in the same project with controlled receipt and cleanup transitions, including a repeated identical poll and final completion per Constitution VIII, FR-015/016, US2/AC5-6 and T164/T170/T182/T266 (contradicts)
- [ ] T272 Translate expiry of the internal S3 deadline for multipart initiation, part reconciliation and completion in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` into the documented retryable `503 dependency-unavailable` response through `src/platform/src/Herberger.Platform.Api/Problems/DependencyFailureHandler.cs`. Keep caller cancellation distinct and preserve durable cleanup and safe retry when storage may already have accepted the operation. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs` with controlled storage deadline coverage for both request paths and recovery after an unconfirmed completion per FR-017/019/039, the dependency-outage edge case and T147/T161/T244 (partial)
