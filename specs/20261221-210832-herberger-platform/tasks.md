---

description: "Task list for the Herberger Platform"
---

# Tasks: Herberger Platform

**Input**: Design documents from `specs/20261221-210832-herberger-platform/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Included. Constitution Principle VII requires automated tests with every behavior
change, and the spec requires contract, access-control, initialization and integration tests
(FR-041 to FR-044). Within each story, write the tests first and confirm that they fail.

**Organization**: Tasks are grouped by user story so each story can be implemented and tested
on its own.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on an unfinished task)
- **[Story]**: The user story the task belongs to (US1 to US7 in [spec.md](spec.md))

## Path Conventions

All paths are relative to the repository root. Platform projects live in
`src/platform/src/Herberger.Platform.<Area>/`, tests in
`src/platform/tests/{unit,integration,contract}/Herberger.Platform.<Kind>Tests/`, and shared
contracts in `src/shared/platform-api/`. Persistence follows research R12: every command or
query class `X.cs` has a co-located `X.sql` embedded resource loaded through `SqlResource`.
Field constraints come from [data-model.md](data-model.md) and are cited as `Entity.field`; they
are not repeated here.

**Execution order note**: User Story 5 (Staff job claiming) runs before User Story 4 (analysis
workflow). Both are P2, and the analysis workflow needs the claim and outcome endpoints to
finish its jobs.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Repository build configuration, the Platform solution, empty projects and CI.

- [X] T001 Create `global.json` (.NET 10 SDK, `rollForward: latestFeature`), `Directory.Build.props` (nullable enabled, implicit usings, `TreatWarningsAsErrors`, `AnalysisLevel` latest-recommended, `EnforceCodeStyleInBuild`) and `Directory.Packages.props` (central package management enabled) at the repository root (research R15)
- [X] T002 [P] Create `.editorconfig` at the repository root with C# formatting, naming and analyzer severity rules and TypeScript/JSON/YAML indentation rules (research R15)
- [X] T003 Add pinned package versions to `Directory.Packages.props`: Dapper, Npgsql, FluentMigrator.Runner.Postgres, WorkflowCore, WorkflowCore.Persistence.PostgreSQL, AWSSDK.S3, Yarp.ReverseProxy, MailKit, Fluid.Core, Microsoft.Extensions.Identity.Core, Microsoft.AspNetCore.OpenApi, Aspire hosting and service-defaults packages, xunit.v3, Testcontainers.PostgreSql, Testcontainers, Microsoft.AspNetCore.Mvc.Testing, Microsoft.Extensions.TimeProvider.Testing, Aspire.Hosting.Testing, a JSON-schema validator for OpenAPI response checks (plan Technical Context)
- [X] T004 Create `src/platform/Herberger.Platform.slnx` and the projects `src/platform/src/Herberger.Platform.{Domain,Processing,Email,Persistence,Storage}/*.csproj` (class libraries), `src/platform/src/Herberger.Platform.Api/Herberger.Platform.Api.csproj` (web), `src/platform/src/Herberger.Platform.AppHost/Herberger.Platform.AppHost.csproj` and `src/platform/src/Herberger.Platform.ServiceDefaults/Herberger.Platform.ServiceDefaults.csproj` (Aspire), with project references following the plan's dependency direction (`Domain` references nothing)
- [X] T005 [P] Create the test projects `src/platform/tests/unit/Herberger.Platform.UnitTests/`, `src/platform/tests/integration/Herberger.Platform.IntegrationTests/` and `src/platform/tests/contract/Herberger.Platform.ContractTests/` (xUnit v3), add them to `src/platform/Herberger.Platform.slnx`, and reference the projects they test (research R15)
- [X] T006 [P] Scaffold the Management Web UI in `src/platform/src/Herberger.Platform.ManagementUi/`: Vite + React + TypeScript (strict), React Router, ESLint, Prettier, Vitest, Testing Library, Playwright with `@axe-core/playwright`; `package.json` scripts `dev`, `build` (output to `../Herberger.Platform.Api/wwwroot`), `lint`, `typecheck`, `test`, `e2e` (research R14, quickstart §1–2)
- [X] T007 [P] Write `docs/ux-conventions.md`: the domain glossary (club, member, administrator, coach, team, match, video, analysis, job, artifact, Staff Manager), feedback patterns (pending state within 100 ms, final success or failure), error-message pattern (what happened, what to do next), confirmation for destructive actions, and WCAG 2.2 AA rules shared with the Client (research R14, Principle VIII)
- [X] T008 [P] Create `.github/workflows/platform.yml`: on pull requests touching `src/platform/**`, `src/shared/platform-api/**` or root build files, install FFmpeg on the runner (`apt-get install ffmpeg`, needed by the media integration tests), then run `dotnet format --verify-no-changes`, `dotnet build -warnaserror`, the unit, integration and contract test projects, and the UI `lint`, `typecheck`, `test` and `e2e` scripts (the `e2e` step uses the runner's Docker and the published Api, per T053) (quickstart §1–2)
- [X] T009 [P] Create `src/platform/src/Herberger.Platform.Domain/README.md`, `src/platform/src/Herberger.Platform.Processing/README.md` and `src/platform/src/Herberger.Platform.Email/README.md` (what belongs and what does not, as in research R1), and add the three projects to the tables in `src/platform/src/README.md` and `src/platform/README.md`

**Checkpoint**: The empty solution builds with warnings as errors, and CI runs.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Infrastructure every story needs: data access, migrations, storage, authentication, authorization, errors, configuration, email outbox and contract scaffolding.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T010 Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowCoreCompatibilityTests.cs`: start a trivial Workflow Core workflow with PostgreSQL persistence in its own `wfc` schema on .NET 10, stop the host, start a new host on the same database and verify the workflow resumes. If it cannot pass, stop and record an architecture change under Principle V instead of choosing a replacement (research R7 risk)
- [X] T011 [P] Create integration test infrastructure in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Infrastructure/`: `PostgresFixture.cs` and `RustFsFixture.cs` (Testcontainers), `SmtpCaptureServer.cs` (in-process SMTP sink that can also simulate an unreachable relay), and `PlatformFactory.cs` (`WebApplicationFactory<Program>` with `FakeTimeProvider`, fixture connection strings and test secrets) (research R15)
- [X] T012 [P] Create domain primitives in `src/platform/src/Herberger.Platform.Domain/Common/`: `Ids.cs` (UUIDv7 generation), `DomainError.cs` and `Result.cs`; all time comes from an injected `TimeProvider` (data-model.md conventions)
- [X] T013 [P] Create `src/platform/src/Herberger.Platform.Persistence/Sql/SqlResource.cs` (loads the co-located embedded `.sql` file for a command or query type, cached), an `EmbeddedResource` glob for `**/*.sql` in `Herberger.Platform.Persistence.csproj`, `src/platform/src/Herberger.Platform.Persistence/PersistenceServiceCollectionExtensions.cs` (NpgsqlDataSource, transaction helper) and `src/platform/src/Herberger.Platform.Persistence/Paging/KeysetPage.cs` (keyset over `(created_at, id)`, default 50, maximum 100, opaque cursor) (research R12)
- [X] T014 Create `src/platform/src/Herberger.Platform.Persistence/Migrations/MigrationRunner.cs`: FluentMigrator runner for the `app` schema with one transaction per migration, plus `GetAppliedVersionAsync` and `LatestVersion` used by readiness (research R8)
- [X] T015 Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210001_Foundation.cs`: the `citext` extension, the `app` schema and the tables for data-model.md Club (Club.name, Club.created_at), Member (Member.email, Member.display_name, Member.is_administrator, Member.status, Member.password_hash, Member.security_stamp, Member.notification_emails_enabled, Member.access_failed_count, Member.lockout_end, Member.invited_by, Member.invited_at, Member.activated_at, Member.revoked_at, Member.version), Member Token (MemberToken.member_id, MemberToken.purpose, MemberToken.token_hash, MemberToken.expires_at, MemberToken.used_at), Email Delivery (EmailDelivery.template, EmailDelivery.recipient, EmailDelivery.model, EmailDelivery.status, EmailDelivery.attempt_count, EmailDelivery.next_attempt_at, EmailDelivery.last_error), Access Denial (AccessDenial.occurred_at, AccessDenial.caller_kind, AccessDenial.caller_id, AccessDenial.operation, AccessDenial.reason) and Data Protection Key
- [X] T016 [P] Create `src/platform/src/Herberger.Platform.Storage/ObjectStore.cs` and `src/platform/src/Herberger.Platform.Storage/StorageServiceCollectionExtensions.cs`: AWSSDK.S3 client (path-style, configured endpoint, credentials from secrets), multipart create/upload-part/complete/abort, 60-second presigned GET, delete, `EnsurePrivateBucketAsync` (research R5, R6, R8)
- [X] T017 [P] Create `src/platform/src/Herberger.Platform.Domain/Members/Member.cs` with the fields and state transitions of data-model.md Member.is_administrator and Member.status, and the last-active-administrator check (FR-012)
- [X] T018 Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210002_Teams.cs` with the tables for data-model.md Team (Team.name with a unique index on name where Team.archived_at is null, Team.archived_at, Team.version) and Team Assignment (TeamAssignment.team_id, TeamAssignment.member_id, TeamAssignment.assigned_at). Teams are foundational because User Stories 2, 3 and 4 all depend on them
- [X] T019 [P] Create `src/platform/src/Herberger.Platform.Domain/Teams/Team.cs` (data-model.md Team.name, Team.archived_at)
- [X] T020 Create the shared team commands and queries in `src/platform/src/Herberger.Platform.Persistence/Teams/`: `SetTeamCoachesCommand` (accepts any member whose data-model.md Member.status is not `revoked`, administrators included, per TeamAssignment.member_id) and `ListTeamsQuery` (all teams for Management endpoints; assigned non-archived teams for the calling member on Client endpoints, whatever their Member.is_administrator value) (each `.cs` + `.sql`)
- [X] T021 Create `src/platform/src/Herberger.Platform.Persistence/Members/MemberUserStore.cs` (Dapper implementation of Identity's user, password, email, security-stamp and lockout stores) and `GetMemberForAuthQuery.cs` + `.sql`; never use Entity Framework stores (research R2)
- [X] T022 Create `src/platform/src/Herberger.Platform.Persistence/DataProtection/PostgresXmlRepository.cs` (`IXmlRepository` over the Data Protection Key table) (research R2)
- [X] T023 Create authentication in `src/platform/src/Herberger.Platform.Api/Authentication/`: `ManagementCookieSetup.cs` (HttpOnly, Secure, SameSite=Strict, antiforgery header `X-XSRF-TOKEN`), `ClientBearerSetup.cs` (one-hour access tokens) and `MemberValidationHandler.cs`, which on every request reloads the member and rejects it when data-model.md Member.status is not `active` or Member.security_stamp changed (FR-008, research R2)
- [X] T024 Create authorization in `src/platform/src/Herberger.Platform.Domain/Authorization/AccessPolicy.cs` (the data-model.md Authorization Rules table) and `src/platform/src/Herberger.Platform.Api/Authorization/Policies.cs` (Administrator, Coach, StaffManager, JobCredential policies; resource checks return 404 when revealing existence would leak data, 403 otherwise) (FR-003, FR-005)
- [X] T025 [P] Create `src/platform/src/Herberger.Platform.Api/Problems/ProblemTypes.cs` and `ProblemMapping.cs`: RFC 9457 documents with the slugs and statuses in contracts/http-conventions.md, user-safe title and detail, `traceId`, no stack traces, SQL or object keys (FR-017, research R13)
- [X] T026 Create `src/platform/src/Herberger.Platform.Api/Authorization/AccessDenialRecorder.cs` and `src/platform/src/Herberger.Platform.Persistence/AccessDenials/RecordAccessDenialCommand.cs` + `.sql`: record every authorization-caused 401, 403 and 404 with data-model.md AccessDenial.caller_kind, AccessDenial.caller_id, AccessDenial.operation (route template only) and AccessDenial.reason; add `PurgeAccessDenialsCommand.cs` + `.sql` run daily by a hosted service for AccessDenial.occurred_at older than 90 days (FR-005)
- [X] T027 [P] Create `src/platform/src/Herberger.Platform.Api/Routing/ApiRoutes.cs`: route groups `/api/management/v1`, `/api/client/v1`, `/api/staff/v1/manager`, `/api/staff/v1/job`; an unknown version returns `400 unsupported-version` listing supported versions; a credential type used on the wrong prefix returns 401 (FR-007, contracts/http-conventions.md)
- [X] T028 [P] Create `src/platform/src/Herberger.Platform.Api/Http/Paging.cs` (`limit`/`cursor` binding, `{ items, nextCursor }`) and `src/platform/src/Herberger.Platform.Api/Http/ETags.cs` (ETag from `version`, `If-Match` required → 428, stale → 409) (FR-021, contracts/http-conventions.md)
- [X] T029 Create the email outbox: `src/platform/src/Herberger.Platform.Email/Outbox/EmailOutbox.cs` (enqueue inside the caller's transaction), `src/platform/src/Herberger.Platform.Persistence/Email/{EnqueueEmailCommand,ClaimDueEmailsQuery,MarkEmailSentCommand,MarkEmailAttemptFailedCommand}.cs` + `.sql`, `src/platform/src/Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` (hosted service; MailKit; automatic retries after 1, 5 and 15 minutes, then `failed`, per data-model.md EmailDelivery.status, EmailDelivery.attempt_count, EmailDelivery.next_attempt_at, EmailDelivery.last_error; removes single-use tokens from EmailDelivery.model after sending) and `src/platform/src/Herberger.Platform.Email/Templates/TemplateRenderer.cs` (Fluid, embedded HTML and text templates, HTML-encoded values, no user-supplied HTML) (research R11)
- [X] T030 [P] Create `src/platform/src/Herberger.Platform.Api/Configuration/HerbergerOptions.cs` and `SecretsConfiguration.cs`: key-per-file provider for `/run/secrets`, options for Club, PublicBaseUrl, Smtp, Media and ReverseProxy from contracts/operations.md, `ValidateOnStart`, a startup error that names a missing secret but never its value, and log redaction of secrets and credentials (FR-037, research R9)
- [X] T031 Create `src/platform/src/Herberger.Platform.ServiceDefaults/Extensions.cs` (OpenTelemetry logs, metrics and traces; `/health/live`) and the composition root `src/platform/src/Herberger.Platform.Api/Program.cs` wiring T013–T030 and serving `wwwroot` with cache-busting file names (FR-014)
- [X] T032 [P] Create `src/shared/platform-api/client.v1.openapi.yaml` and `src/shared/platform-api/staff.v1.openapi.yaml` with info, versioned servers, security schemes and shared components (Problem, Page wrapper, upload-session schemas) from contracts/http-conventions.md, and list both files in `src/shared/platform-api/README.md` (FR-006, research R4)
- [X] T033 [P] Create `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` with info, the `/api/management/v1` server, the cookie security scheme and the shared components from contracts/http-conventions.md, and commit it as the Platform-internal Management API document (contracts/management-api.md, constitution Principle VI, research R4)
- [X] T034 Create `src/platform/tests/contract/Herberger.Platform.ContractTests/Infrastructure/OpenApiDriftTests.cs` (the generated OpenAPI document for each prefix equals its committed file: `/api/client/v1` and `/api/staff/v1` against `src/shared/platform-api`, `/api/management/v1` against `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`) and `ResponseSchemaValidator.cs` (used by later contract tests to validate real responses) (FR-041)
- [X] T035 [P] Write unit tests in `src/platform/tests/unit/Herberger.Platform.UnitTests/Http/`: `PagingTests.cs` (default 50, maximum 100, cursor round trip), `ETagsTests.cs` (428 and 409), `ProblemMappingTests.cs` (no internal details) and `ApiRoutesTests.cs` (`unsupported-version`)
- [X] T036 [P] Write integration tests `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Email/EmailOutboxTests.cs` (a rolled-back transaction sends nothing; relay down → `failed` after 3 attempts; tokens removed after sending) and `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Authorization/AccessDenialRecordingTests.cs`

**Checkpoint**: The foundation is ready. User story work can begin.

---

## Phase 3: User Story 1 - Operator Brings a Club Stamp Online Safely (Priority: P1) 🎯 MVP

**Goal**: One Compose stamp per club, where one-shot initialization (migrations, bucket, first administrator) must succeed before the Platform reports ready.

**Independent Test**: Deploy a fresh stamp and watch readiness; repeat with a failing migration and with a missing secret (quickstart §2, §5).

### Tests for User Story 1 ⚠️

- [X] T037 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/InitializationTests.cs`: a fresh database is fully migrated, the bucket is private, and exactly one first-administrator invitation is queued; a second run changes nothing and exits 0 (FR-035, FR-036)
- [X] T038 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/ReadinessTests.cs`: a failing migration, an older schema version and an unreachable dependency each keep `/health/ready` at 503 with the right status, and every API and Web UI request returns `503 not-ready` (User Story 1 scenarios 2 and 5, SC-001, FR-043)
- [X] T039 [P] [US1] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Operations/SecretsTests.cs`: a missing secret stops `initialize` and the Platform with a message naming the secret; captured logs never contain secret values (User Story 1 scenario 3)

### Implementation for User Story 1

- [X] T040 [P] [US1] Create `src/platform/src/Herberger.Platform.Persistence/Club/EnsureClubCommand.cs` + `.sql` (creates the single row only if absent, per data-model.md Club.name) and `src/platform/src/Herberger.Platform.Persistence/Members/CreateFirstAdministratorInvitationCommand.cs` + `.sql` (invited administrator per data-model.md Member.is_administrator and Member.status, an invitation token per MemberToken.purpose and MemberToken.expires_at, and a queued invitation email, all in one transaction; no-op when an administrator already exists)
- [X] T041 [P] [US1] Create `src/platform/src/Herberger.Platform.Api/Authentication/MemberTokenService.cs`: 256-bit tokens, stored as SHA-256 per data-model.md MemberToken.token_hash, 7-day invitation and 1-hour recovery expiry per MemberToken.expires_at, single use per MemberToken.used_at (research R2)
- [X] T042 [P] [US1] Create the invitation templates `src/platform/src/Herberger.Platform.Email/Templates/invitation.html.liquid` and `invitation.txt.liquid` (link built from `PublicBaseUrl`) (FR-038)
- [X] T043 [US1] Create `src/platform/src/Herberger.Platform.Api/Initialization/InitializeCommand.cs` and run it from `Program.cs` when started with `initialize`: validate configuration and secrets, run migrations, ensure the private bucket, ensure the club and first-administrator invitation, then exit 0; any failure exits non-zero and names the failed step (contracts/operations.md)
- [X] T044 [US1] Create `src/platform/src/Herberger.Platform.Api/Readiness/ReadinessGate.cs` and `ReadinessMiddleware.cs`: compare the applied migration version with `MigrationRunner.LatestVersion`, check PostgreSQL and the object store, report `initializing`, `initialization-failed`, `dependency-unavailable` or `ready` on `/health/ready`, and return `503 not-ready` for every non-health request until ready (FR-035, FR-039)
- [X] T045 [US1] Create `src/platform/src/Herberger.Platform.Api/Hosting/TlsAndForwardedHeaders.cs`: Kestrel HTTPS from the `tls_certificate` and `tls_certificate_password` secrets, or trusted forwarded headers when `Herberger__ReverseProxy__Trusted` is set; never serve plain HTTP outside development (FR-002, research R9)
- [X] T046 [US1] Create `src/platform/src/Herberger.Platform.Api/Dockerfile`: multi-stage build (Node builds the Management Web UI, .NET publishes the Api), Linux runtime image with `ffmpeg` and `ffprobe`, non-root user, default command serves and `initialize` runs initialization (research R1, R10)
- [X] T047 [US1] Create `src/platform/deploy/compose.yaml`: services `platform`, `init` (same image, `initialize`), `postgres` and `rustfs`; key-per-file secrets from contracts/operations.md; health checks; an internal network with no host ports for `postgres` and `rustfs`; `platform` depends on `init` with `service_completed_successfully` and on the others with `service_healthy`; no other services (FR-034)
- [X] T048 [US1] Rewrite `src/platform/deploy/README.md` with operator steps, the secrets and configuration tables from contracts/operations.md, and add `src/platform/deploy/operator.env.example` with placeholder values only; state that no host operating system or CPU architecture is claimed as supported (FR-045, SC-002)

**Checkpoint**: A stamp initializes and reports ready only after success. This is the MVP.

---

## Phase 4: User Story 2 - Administrator Manages the Club (Priority: P1)

**Goal**: Administrators manage members, access, teams, email delivery failures and access denials in the accessible Management Web UI.

**Independent Test**: Sign in as an administrator, invite a member, create a team and assign the member, then revoke the member and confirm they are rejected (quickstart §2).

### Tests for User Story 2 ⚠️

- [X] T049 [P] [US2] Write `src/platform/tests/unit/Herberger.Platform.UnitTests/Domain/MemberTests.cs`: every allowed and forbidden transition of data-model.md Member.status, rotation of Member.security_stamp on administrator-access change and revocation, and the last-administrator rule (FR-012)
- [X] T050 [P] [US2] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MembersEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` (via `ResponseSchemaValidator`); invite queues an email and activation creates an account with exactly the requested administrator access; revocation rejects the member's next request; a member without administrator access gets 403 with a contact in the problem detail; revoking or demoting the last administrator returns `409 last-administrator`; recovery always returns 202; an administrator assigned to one team reaches exactly that team on Client endpoints and is denied others (User Story 2 scenarios 1, 3, 4 and 8)
- [X] T051 [P] [US2] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/TeamsEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` (via `ResponseSchemaValidator`); create, rename and archive; duplicate active names rejected; any member who isn't revoked can be assigned, administrators included, and assigning a revoked member is rejected (data-model.md TeamAssignment.member_id); `If-Match` enforced
- [X] T052 [P] [US2] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/EmailAndAuditEndpointsTests.cs`: responses validate against `management.v1.openapi.yaml` (via `ResponseSchemaValidator`); failed deliveries are listed and can be retried; access denials are listed; the administrator can turn notification emails off (FR-011, FR-005, FR-038b)
- [X] T053 [P] [US2] Write Playwright tests `src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts`: sign in, invite, assign, revoke and archive using only the keyboard; axe reports no WCAG 2.2 AA violations on every page; pending feedback appears within 100 ms; no coaching screens exist (FR-013, FR-015, FR-016, SC-006, SC-007, SC-008). Add `src/platform/src/Herberger.Platform.ManagementUi/e2e/global-setup.ts`, which starts PostgreSQL and RustFS with Testcontainers, runs the Platform's `initialize` step, starts the Platform serving the built UI, and seeds an administrator and a coach; `global-teardown.ts` stops everything

### Implementation for User Story 2

- [X] T054 [P] [US2] Extend `src/platform/src/Herberger.Platform.Domain/Members/Member.cs` with invite, activate, grant or remove administrator access, revoke and reinvite operations (data-model.md Member.status, Member.is_administrator, Member.security_stamp)
- [X] T055 [US2] Create member commands and queries in `src/platform/src/Herberger.Platform.Persistence/Members/`: `InviteMemberCommand`, `ActivateMemberCommand`, `SetAdministratorAccessCommand`, `RevokeMemberCommand`, `ReinviteMemberCommand`, `ListMembersQuery`, `SetNotificationSettingCommand` (each `.cs` + `.sql`; administrator-access and revocation changes use a guarded update that keeps at least one active administrator; data-model.md Member.email, Member.display_name, Member.notification_emails_enabled, Member.version)
- [X] T056 [P] [US2] Create the administrator team commands in `src/platform/src/Herberger.Platform.Persistence/Teams/`: `CreateTeamCommand`, `RenameTeamCommand` and `ArchiveTeamCommand` (each `.cs` + `.sql`; data-model.md Team.name, Team.archived_at, Team.version), building on the team tables and queries from the Foundational phase
- [X] T057 [P] [US2] Create the recovery templates `src/platform/src/Herberger.Platform.Email/Templates/recovery.html.liquid` and `recovery.txt.liquid`
- [X] T058 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/AuthEndpoints.cs`: sign-in, sign-out, invitation activation, recovery request (always 202) and recovery reset per contracts/management-api.md, using `MemberTokenService` and Identity lockout; add its paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass
- [X] T059 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/MembersEndpoints.cs` and `TeamsEndpoints.cs` per contracts/management-api.md (paging, `If-Match`, `last-administrator` problem, invitation email queued in the same transaction); add its paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass
- [X] T060 [US2] Create `src/platform/src/Herberger.Platform.Api/Management/EmailDeliveriesEndpoints.cs` (list failed, retry), `AccessDenialsEndpoints.cs` and `MeEndpoints.cs` (`GET /me`, `PATCH /me/notification-settings`), with `src/platform/src/Herberger.Platform.Persistence/Email/{ListEmailDeliveriesQuery,RetryEmailDeliveryCommand}.cs` + `.sql` and `src/platform/src/Herberger.Platform.Persistence/AccessDenials/ListAccessDenialsQuery.cs` + `.sql`; add its paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass
- [X] T061 [US2] Create the UI foundation in `src/platform/src/Herberger.Platform.ManagementUi/src/`: `api/client.ts` (fetch with cookie, `X-XSRF-TOKEN`, problem-document parsing, ETag handling), `components/` (pending indicator shown within 100 ms, final-state notice, confirmation dialog, accessible form fields and data table with paging), `routes.tsx` and an app shell with a skip link, following `docs/ux-conventions.md` (FR-015 to FR-017)
- [X] T062 [US2] Create the pages `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{SignIn,ActivateInvitation,Recovery,NoPermission}.tsx`; `NoPermission` tells a coach they lack permission and whom to contact (User Story 2 scenario 4)
- [X] T063 [US2] Create the pages `src/platform/src/Herberger.Platform.ManagementUi/src/pages/{Members,Teams,EmailDeliveries,AccessDenials,Settings}.tsx` with component tests in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/`

**Checkpoint**: Club administration works on its own through the Management Web UI.

---

## Phase 5: User Story 3 - Coach Works With Teams, Matches and Video (Priority: P1)

**Goal**: Coaches use the Client contract to read their teams, manage matches, upload video resumably, and stream accepted video; uploads are inspected and prepared.

**Independent Test**: Using only `client.v1.openapi.yaml`, list teams, create a match, upload and stream a video, then try the same on another team (quickstart §2).

### Tests for User Story 3 ⚠️

- [X] T064 [P] [US3] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientTeamsMatchesContractTests.cs` and `ClientVideosContractTests.cs`: responses validate against `client.v1.openapi.yaml`; an administrator who isn't assigned to the team, a coach of another team, a revoked coach and an anonymous caller each get the documented denial on every endpoint (FR-041, FR-042, SC-003)
- [X] T065 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/UploadSessionTests.cs`: an interrupted upload resumes, a re-sent part replaces the old one, completion yields exactly one `pending` video, repeated completion returns the same result, sessions inactive for 24 hours are aborted (advance `FakeTimeProvider`), oversized uploads get 413; with the object store stopped during completion, the upload returns a retryable 503 and no video row is created (FR-019, edge cases)
- [X] T066 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaIntakeTests.cs`: generate small clips with FFmpeg at test time; H.264 in MKV is accepted with a fast-start MP4 rendition and recorded properties; an unsupported codec is rejected with a reason and next step; no more than 2 FFmpeg processes run at once (FR-024, FR-025)
- [X] T067 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Media/MediaReadTests.cs`: `Range: bytes=1000000-` returns 206 and streams; `HEAD` and `If-Range` work; a cancelled read stops the upstream request; Platform memory stays flat while reading a 2 GiB object; object-store locations never appear in responses (FR-023)
- [X] T068 [P] [US3] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MediaDeletionTests.cs`: an administrator deletes a video with `If-Match`, its stored objects are removed, and coaches no longer see it; archiving a match hides its media without deleting it (FR-026)

### Implementation for User Story 3

- [X] T069 [US3] Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210003_MatchesMedia.cs` with the tables for data-model.md Match (Match.team_id, Match.title, Match.kickoff_at, Match.notes, Match.archived_at, Match.version), Upload Session (UploadSession.purpose, UploadSession.owner_member_id, UploadSession.owner_job_attempt_id with a check that exactly one owner is set (created without a foreign key, because the Job Attempt table is added in T085), UploadSession.target_key, UploadSession.s3_upload_id, UploadSession.declared_size, UploadSession.parts as a child table, UploadSession.status, UploadSession.last_activity_at) and Video (Video.match_id, Video.uploaded_by, Video.original_file_name, Video.source_key, Video.playback_key, Video.inspection_state, Video.rejection_reason, Video.container, Video.video_codec, Video.audio_codec, Video.duration_ms, Video.width, Video.height, Video.frame_rate, Video.size_bytes, Video.deleted_at), and Member Refresh Token (MemberRefreshToken.member_id, MemberRefreshToken.token_hash, MemberRefreshToken.expires_at, MemberRefreshToken.revoked_at, MemberRefreshToken.replaced_by)
- [X] T070 [P] [US3] Create `src/platform/src/Herberger.Platform.Domain/Matches/Match.cs` (data-model.md Match.title, Match.notes as plain text, Match.archived_at) and `src/platform/src/Herberger.Platform.Domain/Media/Video.cs` with the transitions of Video.inspection_state and the rule that Video.rejection_reason is required when rejected
- [X] T071 [US3] Create Client authentication in `src/platform/src/Herberger.Platform.Api/Client/AuthEndpoints.cs` and `src/platform/src/Herberger.Platform.Persistence/Members/RefreshTokens/{IssueRefreshTokenCommand,RotateRefreshTokenCommand,RevokeRefreshTokenCommand}.cs` + `.sql`: token, refresh (14-day tokens that rotate on use; revoked members get 401) and logout per contracts/client-api.md; plus `GET /me` and `PATCH /me/notification-settings` (FR-038b)
- [X] T072 [P] [US3] Create match and video queries and commands in `src/platform/src/Herberger.Platform.Persistence/Matches/` (`ListTeamMatchesQuery`, `GetMatchQuery`, `CreateMatchCommand`, `UpdateMatchCommand`, `ArchiveMatchCommand`) and `src/platform/src/Herberger.Platform.Persistence/Videos/` (`ListMatchVideosQuery`, `GetVideoQuery`, `CreateVideoCommand`, `RecordInspectionCommand`, `DeleteVideoCommand`) (each `.cs` + `.sql`; coach queries filter on team assignment and on data-model.md Team.archived_at, Match.archived_at and Video.deleted_at)
- [X] T073 [US3] Create `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` and `src/platform/src/Herberger.Platform.Persistence/Uploads/` commands and queries: create (part size 8–64 MiB, at most 10,000 parts, size limit per data-model.md UploadSession.declared_size), stream each part straight into an S3 multipart part, list received parts, complete idempotently, abort; owner is either a member or a job attempt (UploadSession.owner_member_id, UploadSession.owner_job_attempt_id); add `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs` (hosted service aborting sessions whose UploadSession.last_activity_at is 24 hours old) (research R5)
- [X] T074 [US3] Create `src/platform/src/Herberger.Platform.Api/Media/MediaReadForwarder.cs`: authorize, presign a 60-second GET, forward with YARP `IHttpForwarder` passing `Range`, `If-Range` and conditional headers, stream the response, and cancel upstream on client abort (research R6)
- [X] T075 [P] [US3] Create `src/platform/src/Herberger.Platform.Processing/Media/FfmpegSupervisor.cs` (at most 2 concurrent processes, timeout, exit code and stderr captured), `MediaInspector.cs` (`ffprobe` JSON → recorded properties) and `MediaPreparer.cs` (remux to fast-start MP4 without re-encoding); accepted formats and limits come from `HerbergerOptions.Media` (research R10)
- [X] T076 [US3] Create `src/platform/src/Herberger.Platform.Processing/Workflows/MediaIntakeWorkflow.cs`: inspect, prepare, then accept (set data-model.md Video.playback_key) or reject with a user-safe Video.rejection_reason and next step; started when a video upload completes (FR-024, FR-025)
- [X] T077 [US3] Create `src/platform/src/Herberger.Platform.Api/Client/TeamsMatchesEndpoints.cs` and `VideosEndpoints.cs` per contracts/client-api.md (teams, matches with `If-Match`, archive, video upload sessions, video list and detail, playback via `MediaReadForwarder` returning 409 until accepted); administrators get the same team-scoped access as any other member
- [X] T078 [US3] Create `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` (`GET /videos`, `DELETE /videos/{id}` with `If-Match`, removing stored objects) and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx` with a confirmation dialog (FR-026); add its paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass
- [X] T079 [US3] Add the auth, me, teams, matches and videos paths to `src/shared/platform-api/client.v1.openapi.yaml` so that `OpenApiDriftTests` pass

**Checkpoint**: Coaches can upload and stream video through the published Client contract.

---

## Phase 6: User Story 5 - Trusted Contributor Supplies Compute Without Seeing Other Data (Priority: P2)

**Goal**: Registered Staff Managers discover and claim jobs; each container gets a credential for one job attempt only; claims expire and retry by the agreed rules.

**Independent Test**: Register a Manager, seed a detection job with a test fixture, claim it, and verify the job credential reaches only that job and stops working when the attempt ends (quickstart §2).

### Tests for User Story 5 ⚠️

- [X] T080 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/StaffManagerContractTests.cs`: Manager endpoint responses validate against `staff.v1.openapi.yaml` (via `ResponseSchemaValidator`); discovery returns only job kind, resource needs and attempt number; a revoked or unknown Manager gets 401; 20 concurrent claims on one job produce exactly one 201 (SC-010)
- [X] T081 [P] [US5] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Staff/JobCredentialIsolationTests.cs`: job endpoint responses validate against `staff.v1.openapi.yaml` (via `ResponseSchemaValidator`); a job credential reads its own inputs, gets 404 for another job's input and 401 on Manager, Client and Management endpoints, and gets 401 after the attempt ends, including `GET /job`; only a repeated outcome report still returns the stored outcome (User Story 5 scenarios 5 and 6, FR-042)
- [X] T082 [P] [US5] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ClaimExpiryTests.cs`: with `FakeTimeProvider`, 5 minutes without progress expires the attempt and makes the job available again; progress renews the claim; the third failed or expired attempt marks the job failed and queues one email per active administrator who has notification emails on (FR-030, FR-038a, FR-038b)
- [X] T083 [P] [US5] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/ManagerRevocationTests.cs`: revocation ends every open attempt as failed, invalidates its credentials and queues one revocation email to the registered contact address with no club data (User Story 5 scenario 2, FR-038a)
- [X] T084 [P] [US5] Write `src/platform/tests/unit/Herberger.Platform.UnitTests/Domain/JobTests.cs`: every transition of data-model.md Job.state, attempt limits per Job.max_attempts, and that an outcome with unmet resource needs is a failure (FR-028a)

### Implementation for User Story 5

- [X] T085 [US5] Create migration `src/platform/src/Herberger.Platform.Persistence/Migrations/M202612210004_Processing.cs` with the tables for data-model.md Staff Manager Registration (StaffManagerRegistration.display_name, StaffManagerRegistration.contact_email, StaffManagerRegistration.secret_hash, StaffManagerRegistration.status, StaffManagerRegistration.registered_by, StaffManagerRegistration.registered_at, StaffManagerRegistration.revoked_by, StaffManagerRegistration.revoked_at, StaffManagerRegistration.last_seen_at), Analysis (Analysis.video_id, Analysis.requested_by, Analysis.workflow_instance_id, Analysis.stage, Analysis.stage_changed_at, Analysis.failure_reason), Job (Job.analysis_id, Job.kind, Job.required_cpu_cores, Job.required_memory_mib, Job.requires_gpu, Job.state, Job.attempt_count, Job.max_attempts, Job.failure_reason, Job.version), Job Attempt (JobAttempt.job_id, JobAttempt.attempt_number, JobAttempt.manager_id, JobAttempt.credential_hash, JobAttempt.claimed_at, JobAttempt.last_progress_at, JobAttempt.progress_percent, JobAttempt.ended_at, JobAttempt.result, JobAttempt.outcome_payload) and Artifact (Artifact.analysis_id, Artifact.job_attempt_id, Artifact.kind with a unique index on `(analysis_id, kind)`, Artifact.object_key, Artifact.content_type, Artifact.size_bytes, Artifact.deleted_at), and the foreign key from data-model.md UploadSession.owner_job_attempt_id to the Job Attempt table
- [X] T086 [P] [US5] Create `src/platform/src/Herberger.Platform.Domain/Processing/Job.cs`, `JobAttempt.cs` and `ResourceNeeds.cs` with the transitions of data-model.md Job.state and JobAttempt.result, the 5-minute expiry rule on JobAttempt.last_progress_at, and failure when resource needs were unmet (FR-028a, FR-030)
- [X] T087 [P] [US5] Create `src/platform/src/Herberger.Platform.Domain/Notifications/NotificationRules.cs` for the job-failed rule (active administrators with data-model.md Member.notification_emails_enabled) and the manager-revoked rule (StaffManagerRegistration.contact_email, never filtered by member settings) (FR-038a, FR-038b)
- [X] T088 [US5] Create `src/platform/src/Herberger.Platform.Api/Authentication/StaffCredentials.cs` and `StaffCredentialHandler.cs`: 256-bit secrets with `hm_` and `hj_` prefixes stored as SHA-256 in data-model.md StaffManagerRegistration.secret_hash and JobAttempt.credential_hash, validated against PostgreSQL on every request; a job credential is valid only while JobAttempt.ended_at is null, except for repeated outcome reports, which return the stored outcome (research R3, FR-029, FR-031)
- [X] T089 [US5] Create Staff commands and queries in `src/platform/src/Herberger.Platform.Persistence/Staff/`: `RegisterManagerCommand`, `RevokeManagerCommand` (ends open attempts in the same transaction), `ListManagersQuery`, `ListManagerAttemptsQuery`, `ListAvailableJobsQuery` (oldest first, filters `kind`, `maxCpuCores`, `maxMemoryMib`, `gpuAvailable`), `ClaimJobCommand` (guarded update on data-model.md Job.state and Job.version), `ReleaseClaimCommand`, `RecordProgressCommand` (JobAttempt.progress_percent 0–100), `ExpireStaleClaimsCommand` and `RecordOutcomeCommand` (stores the first outcome in JobAttempt.outcome_payload and returns it on repeats) (each `.cs` + `.sql`) (FR-028, FR-031)
- [X] T090 [US5] Create `src/platform/src/Herberger.Platform.Processing/Jobs/JobCoordinator.cs` (claim, release, progress, outcome; ends an attempt as failed, retries up to data-model.md Job.max_attempts, then marks the job failed and enqueues the job-failed emails in the same transaction; publishes a Workflow Core `job-attempt-ended` event keyed by job) and `ClaimExpiryService.cs` (hosted service every 30 seconds using `TimeProvider`) (FR-030, research R7)
- [X] T091 [P] [US5] Create the templates `src/platform/src/Herberger.Platform.Email/Templates/job-failed.{html,txt}.liquid` and `manager-revoked.{html,txt}.liquid` (no club data in the revocation email)
- [X] T092 [US5] Create `src/platform/src/Herberger.Platform.Api/Staff/ManagerEndpoints.cs` and `JobEndpoints.cs` per contracts/staff-api.md: job discovery, claim, release and `GET /manager/me`; job descriptor, input streaming via `MediaReadForwarder` (only listed inputs), progress, artifact upload sessions via `UploadSessionService` with the attempt as owner (artifact kind must match the job), and the idempotent outcome report (artifacts from another attempt get 409)
- [X] T093 [US5] Create `src/platform/src/Herberger.Platform.Api/Management/StaffManagersEndpoints.cs` (register returns the secret once, revoke, list, attempts) and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx` (one-time secret display with copy, revocation confirmation) (FR-010); add its paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass
- [X] T094 [US5] Add the Manager and job paths to `src/shared/platform-api/staff.v1.openapi.yaml` so that `OpenApiDriftTests` pass

**Checkpoint**: Contributors can claim and complete jobs without access to other club data.

---

## Phase 7: User Story 4 - Coach Requests and Follows Video Analysis (Priority: P2)

**Goal**: Coaches request analysis of an accepted video and follow it through detection and rendering to results; the requesting coach is emailed about the outcome.

**Independent Test**: Request analysis, let a test Manager complete both jobs through the Staff API, and follow progress and results through the Client API (quickstart §2).

### Tests for User Story 4 ⚠️

- [X] T095 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisWorkflowTests.cs`: a request creates a detection job with declared resource needs; detection success creates the render job; render success completes the analysis with both artifacts linked; a final job failure fails the analysis with a user-safe reason; archiving the match or its team, or deleting the video, withdraws the analysis and invalidates open credentials (User Story 4 scenarios 1–5)
- [X] T096 [P] [US4] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisNotificationTests.cs`: only the requesting coach is emailed on completion or final failure; nothing is sent if they turned notification emails off, were revoked or are no longer assigned to the team (FR-038a, FR-038b)
- [X] T097 [P] [US4] Write `src/platform/tests/contract/Herberger.Platform.ContractTests/Client/ClientAnalysesContractTests.cs`: analysis and artifact responses validate against `client.v1.openapi.yaml`; requesting analysis of a non-accepted video returns 409; artifacts stream with range support; access denials as in T064

### Implementation for User Story 4

- [X] T098 [P] [US4] Create `src/platform/src/Herberger.Platform.Domain/Processing/Analysis.cs` with the transitions of data-model.md Analysis.stage (updating Analysis.stage_changed_at), and extend `src/platform/src/Herberger.Platform.Domain/Notifications/NotificationRules.cs` with the analysis-outcome rule for Analysis.requested_by
- [X] T099 [P] [US4] Add default resource needs per job kind to `HerbergerOptions` in `src/platform/src/Herberger.Platform.Api/Configuration/HerbergerOptions.cs`, used to fill data-model.md Job.required_cpu_cores, Job.required_memory_mib and Job.requires_gpu (FR-028a)
- [X] T100 [US4] Create analysis commands and queries in `src/platform/src/Herberger.Platform.Persistence/Analyses/`: `CreateAnalysisCommand` (requires data-model.md Video.inspection_state `accepted`), `CreateJobCommand`, `AdvanceAnalysisStageCommand`, `WithdrawAnalysisCommand` (withdraws open jobs and ends their attempts), `CreateArtifactCommand` (reuses the existing artifact for the same Artifact.analysis_id and Artifact.kind), `GetAnalysisQuery`, `ListMatchAnalysesQuery`, `ListAnalysesByStageQuery` (each `.cs` + `.sql`)
- [X] T101 [US4] Create `src/platform/src/Herberger.Platform.Processing/Workflows/AnalysisWorkflow.cs`: create detection job → wait for `job-attempt-ended` until success or final failure → create render job → wait → complete, recording artifacts and enqueueing the requesting coach's email; a final failure or withdrawal ends the workflow (research R7, FR-027, FR-032)
- [X] T102 [US4] Hook withdrawal into `ArchiveMatchCommand` (T072), into `ArchiveTeamCommand` (T056, for every match of the team) and the video and artifact deletion in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` (T078) through `WithdrawAnalysisCommand`, and extend `MediaEndpoints.cs` with `DELETE /artifacts/{id}` (FR-026, edge cases); add `DELETE /artifacts/{id}` to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`
- [X] T103 [P] [US4] Create the templates `src/platform/src/Herberger.Platform.Email/Templates/analysis-completed.{html,txt}.liquid` and `analysis-failed.{html,txt}.liquid`
- [X] T104 [US4] Create `src/platform/src/Herberger.Platform.Api/Client/AnalysesEndpoints.cs` per contracts/client-api.md (request analysis, list, detail with stage, `stageChangedAt`, failure reason and artifacts, artifact streaming via `MediaReadForwarder`) and add the paths to `src/shared/platform-api/client.v1.openapi.yaml` (FR-020, FR-033)
- [X] T105 [US4] Create `src/platform/src/Herberger.Platform.Api/Management/AnalysesEndpoints.cs` and the page `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Analyses.tsx` showing club-wide stage, last change and failure reason (FR-011, FR-033); add its paths to `src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml` so that `OpenApiDriftTests` pass

**Checkpoint**: The full analysis flow works end to end through the published contracts.

---

## Phase 8: User Story 6 - Work Survives a Platform Restart (Priority: P2)

**Goal**: Workflows, claims and results survive restarts and continue within 60 seconds of readiness.

**Independent Test**: Start analyses at different stages, restart the Platform, and check that each workflow keeps its state and continues (quickstart §4).

### Tests for User Story 6 ⚠️

- [X] T106 [US6] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs`: restart the Platform host against the same database with analyses waiting, claimed and completed; each keeps its stage and no result is lost; a claimed job's outcome reported after the restart is accepted; a claim whose Manager never returns expires under the normal rule; an outcome reported before and after the restart advances the workflow once; workflows resume within 60 seconds of readiness (User Story 6 scenarios 1–4, SC-004)

### Implementation for User Story 6

- [X] T107 [US6] Create `src/platform/src/Herberger.Platform.Processing/Recovery/StartupReconciler.cs`: once readiness is reached, start Workflow Core and republish `job-attempt-ended` events for attempts whose stored outcome was not yet consumed by their workflow; register it in `src/platform/src/Herberger.Platform.Api/Program.cs` so no workflow or expiry processing starts before readiness (FR-027, FR-031)
- [X] T108 [US6] Make `ClaimExpiryService`, `EmailDispatcher` and `AbandonedUploadCleanup` wait for readiness and recompute their state from the database on start, in `src/platform/src/Herberger.Platform.Processing/Jobs/ClaimExpiryService.cs`, `src/platform/src/Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` and `src/platform/src/Herberger.Platform.Api/Uploads/AbandonedUploadCleanup.cs`

**Checkpoint**: Restarts lose no work.

---

## Phase 9: User Story 7 - Developer Runs the Platform Locally (Priority: P3)

**Goal**: One command starts PostgreSQL, RustFS, initialization, the Platform and the Vite development server.

**Independent Test**: Run the AppHost and use the Management Web UI and the Client contract against it (quickstart §3).

### Tests for User Story 7 ⚠️

- [X] T109 [US7] Write `src/platform/tests/integration/Herberger.Platform.IntegrationTests/LocalDevelopment/AppHostSmokeTests.cs` with Aspire's testing host: all five resources start, `initialize` completes before the Platform, `/health/ready` reports `ready`, and no Staff or Client resource exists (FR-040)

### Implementation for User Story 7

- [X] T110 [US7] Implement `src/platform/src/Herberger.Platform.AppHost/Program.cs`: PostgreSQL and a RustFS container with development parameters as secrets, the Api project run once with `initialize`, the Api project waiting for that run to complete, and the Management Web UI Vite development server proxying `/api` to the Api; no Staff or Client resources (FR-040, FR-004a of the layout spec)
- [X] T111 [US7] Update `src/platform/src/Herberger.Platform.AppHost/README.md` with prerequisites and the one-command start, and state that these are development prerequisites, not support claims

**Checkpoint**: All user stories are independently functional.

---

## Phase 10: Polish & Cross-Cutting Concerns

**Purpose**: Performance measurement, hardening, documentation and final validation.

- [X] T112 [P] Write k6 scripts `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/management-ui.js` (95% of Management actions within 1 s) and `media-range.js` (range-read first byte within 500 ms), and a short `README.md` in the same folder on running them against a Compose stamp (research R16, SC-005, SC-006)
- [X] T113 [P] Add security headers in `src/platform/src/Herberger.Platform.Api/Hosting/SecurityHeaders.cs` (HSTS, a content-security policy suited to the built UI, `X-Content-Type-Options`, frame denial) and verify them in `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Hosting/SecurityHeadersTests.cs`
- [X] T114 [P] Create `docs/platform-release-checklist.md`: each release lists the exact deployment combinations it tested and claims nothing else, including no GPU qualification (FR-045, Principle IV)
- [X] T115 [P] Update `src/platform/README.md`, `src/platform/src/Herberger.Platform.Api/README.md`, `src/platform/src/Herberger.Platform.Persistence/README.md`, `src/platform/src/Herberger.Platform.Storage/README.md` and `src/shared/platform-api/README.md` to describe what is now implemented, without implying qualified support
- [X] T116 Run the full manual review of every Management Web UI page against `docs/ux-conventions.md` and WCAG 2.2 AA, and fix findings in `src/platform/src/Herberger.Platform.ManagementUi/src/` (SC-007)
- [X] T117 Run every check in `specs/20261221-210832-herberger-platform/quickstart.md` (§1–6), including the Compose smoke test and the timed operator walkthrough for SC-002, and record the results and the measured performance in the pull request. §1 passed in the implement agent run; §2 (and the automated part of §4) runs in the implement workflow's Build and test step; §3, §4 and §6 are a manual pre-merge checklist in the pull request; §5 and SC-002 are deferred until a temporary stamp environment exists

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies.
- **Foundational (Phase 2)**: Depends on Setup. Blocks all user stories. T010 must pass before any Workflow Core work.
- **User stories (Phases 3–9)**: Depend on Foundational.
- **Polish (Phase 10)**: Depends on the stories being delivered.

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

- **US1, US2, US3 and US7**: Independent of each other once Foundational is done; the team tables and shared team queries that US2, US3 and US4 use are built in the Foundational phase. US1 also uses `MemberTokenService` (T041), which US2 reuses.
- **US5**: Needs US3's upload sessions and media reads (T073, T074). Its tests seed jobs directly.
- **US4**: Needs US3 (accepted videos) and US5 (claim and outcome endpoints).
- **US6**: Needs US4 and US5 (workflows and claims to recover).

### Within Each User Story

- Tests are written first and must fail before implementation.
- Migration → domain → persistence → services and workflows → endpoints → OpenAPI and UI.

### Parallel Opportunities

- **Setup**: T002, T005, T006, T007, T008 and T009 can run in parallel after T001.
- **Foundational**: T011, T012, T013, T016, T017, T019, T025, T027, T028, T030, T032 and T033 can run in parallel; T035 and T036 once their targets exist.
- **Stories**: all test tasks marked [P] within a story run together; after Foundational, US1, US2, US3 and US7 can be worked on in parallel.

---

## Parallel Example: User Story 3

```text
# Tests first, together:
Task: "T064 Client teams/matches/videos contract tests"
Task: "T065 Upload session integration tests"
Task: "T066 Media intake integration tests"
Task: "T067 Media read integration tests"
Task: "T068 Media deletion integration tests"

# Then independent building blocks, together:
Task: "T070 Match and Video domain"
Task: "T072 Match and video commands and queries"
Task: "T075 FFmpeg supervisor, inspector and preparer"
```

---

## Implementation Strategy

### MVP First (User Story 1)

1. Complete Phase 1 (Setup) and Phase 2 (Foundational), including the Workflow Core compatibility test (T010).
2. Complete Phase 3 (US1): a stamp that initializes safely and reports ready.
3. **Stop and validate** with quickstart §2 and §5.

### Incremental Delivery

1. US1 → a deployable, safely initialized stamp.
2. US2 → club administration.
3. US3 → coaches upload and stream video.
4. US5 → contributors can claim work.
5. US4 → full analysis with results and notifications.
6. US6 → restart safety verified.
7. US7 → one-command local development.

Each increment keeps the earlier stories' tests passing.

---

## Notes

- [P] tasks touch different files and have no dependency on unfinished tasks.
- Every story's tests must fail before implementation and pass after it.
- Commit after each task or logical group, and stop at any checkpoint to validate.
- Never add a separate UI container, workflow server, broker or cache, and never use Entity Framework in Platform code.

## Phase 11: Convergence

- [X] T118 [US3] When an administrator deletes a video, also soft-delete its analyses' artifacts and remove their stored objects, which include the rendered overlay copy of the footage, in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs`. Add the data-model.md `Video.deleted_at` filter to the coach paths of `ListMatchAnalysesQuery.sql`, `GetAnalysisQuery.sql` and `GetArtifactQuery.sql` in `src/platform/src/Herberger.Platform.Persistence/Analyses/`, so the analyses and artifacts of a deleted video are no longer visible or streamable to coaches. Extend `src/platform/tests/integration/Herberger.Platform.IntegrationTests/Management/MediaDeletionTests.cs` to cover a deleted video with a completed analysis per FR-026 (partial)
- [X] T119 Give the remaining one-part user-facing error details a next step: the out-of-scope 404 in `src/platform/src/Herberger.Platform.Api/Authorization/DenialResultHandler.cs` (without revealing whether the resource exists, FR-005), the unknown-route 404 in `src/platform/src/Herberger.Platform.Api/Routing/ApiRoutes.cs`, and "This upload doesn't exist." and "This upload is already complete." in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs`, per FR-017 (partial)

## Phase 12: Convergence

- [X] T120 CRITICAL Gate readiness, non-health requests and background processing on durable evidence that every initialization step succeeded, not just the migration version; `ReadinessGate` currently sets `_schemaConfirmed` before checking the object store and cannot detect failure of the later club step in `InitializeCommand`. Add regression tests for failure after migrations and for an unavailable object store on the first readiness check per Constitution III, FR-035 and FR-039 (contradicts)
- [X] T121 CRITICAL Make video and artifact object deletion in `src/platform/src/Herberger.Platform.Api/Management/MediaEndpoints.cs` recoverable and idempotent when object-store deletion fails after the database transaction, and coordinate it with in-flight media preparation so deleted objects cannot be recreated or orphaned. Add regression tests for interrupted deletion, retry, and concurrent intake per Constitution II and FR-026 (partial)
- [X] T122 CRITICAL Replace the silent member-loading failure and 20-page cutoff in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx` with accessible failure and retry feedback and a complete, bounded way to select eligible coaches without silently omitting members. Add component tests for a failed load and members beyond the current cutoff per Constitution VI and VIII and FR-008 (partial)
- [X] T123 CRITICAL Complete the non-deferred quickstart checks still outstanding in pull request #6, including local orchestration, restart recovery and measured UI, media and memory performance; record results in the pull request without treating the deferred Compose stamp walkthrough as completed per Constitution IX, T117, SC-005 and SC-006 (partial) Moved to the manual pre-merge checklist in the pull request #6 description (§3 local orchestration, §4 restart recovery, §6 performance); §5 and SC-002 stay deferred. These checks need a Docker-capable machine and a human, so the implement agent cannot run them.
- [X] T124 Recover video intake when `VideosEndpoints.CompleteUploadAsync` commits a pending video but `MediaIntake.StartAsync` fails or the process stops before scheduling; ensure repeated completion and startup recovery create at most one intake and eventually inspect the video, with regression tests per FR-024 and US3/AC2 (partial)
- [X] T125 Reliably retry persisted job-end and withdrawal notifications when Workflow Core event publication fails while the Platform remains running; `JobCoordinator` and `AnalysisRequests` currently only log failures, and `StartupReconciler` repairs them only at startup. Add integration tests for recovery without restarting and idempotent workflow advancement per FR-027 and FR-031 (partial)
- [X] T126 Require a successful detection or render outcome to include the completed artifact for its job kind before settling the job and advancing the analysis; currently `JobEndpoints.ReportOutcomeAsync` accepts an empty list and `AnalysisWorkflow.SettleJobStep` advances without results. Cover missing, duplicate and valid artifact outcomes and update the contract as needed per FR-020 and US4/AC3-AC5 (partial)

## Phase 13: Convergence

- [X] T127 CRITICAL Add live response-contract coverage for the Management analysis list and detail, artifact deletion, and Management account flows (sign-in, sign-out, activation and recovery), and cover the Client token success response; use the existing response validator and test required status codes, response bodies and headers rather than relying only on OpenAPI route drift checks per Constitution VII, FR-041 and SC-009 (partial)
- [X] T128 Keep video intake pending when the source object cannot be read because the object store is temporarily unavailable; distinguish storage failures from invalid footage in `MediaInspector`, `MediaPreparer` and `MediaIntakeWorkflow`, and verify intake recovers after a real object-store interruption without rejecting valid footage per FR-024, FR-025 and US3/AC2 (partial)
- [X] T129 Support large playback renditions within the plan's 20 GiB video limit using bounded multipart writes in `Herberger.Platform.Storage` and `MediaPreparer`, instead of sending every rendition as one S3 PUT; verify multipart playback preparation and cleanup of a failed rendition upload per FR-024 and plan: storage and size limits (partial)
- [X] T130 Make cleanup of a rendition recreated by in-flight intake after video deletion survive an interruption between storing the rendition and queuing its deletion in `FinishIntakeStep`; verify that resuming intake for the deleted video removes the rendition even if the original deletion queue was already drained per FR-026 and T121 (partial)
- [X] T131 Recover persisted analysis requests whose Workflow Core scheduling or instance recording fails while the Platform stays running; make `AnalysisRequests` and `StartupReconciler` retry missing starts periodically without scheduling multiple instances, and verify recovery without a restart per FR-027 and US4/AC1 (partial)
- [X] T132 Make abandoned upload cleanup recoverable and idempotent when object-store abort fails after `UploadSessionService` marks a session aborted, and ensure cancellation racing with completion leaves no untracked object; add integration tests for retry and the completion race per FR-019, T073 and T108 (partial)
- [X] T133 Correct the Processing status page in `Analyses.tsx` to explain three attempts total, not three retries after the initial attempt, per FR-030 (contradicts)

## Phase 14: Convergence

- [X] T134 CRITICAL Cover the remaining live OpenAPI response gaps, including successful Staff artifact upload creation, part writes, completion and cancellation, and successful Client and Staff media `HEAD` responses. Reuse the contract fixtures to check exact statuses, documented headers and body shape, and fix `ResponseSchemaValidator` to reject unexpected bodies without a content type on bodyless responses. Add a validator regression test per Constitution VII, FR-041 and SC-009 (partial)
- [X] T135 CRITICAL Make `usePagedList.ts` show an actionable retry state when a successful HTTP response cannot be decoded, and prevent an older Load more response from changing rows, cursors or errors after a filter change or reload. Add component tests with malformed data and deferred responses per Constitution VI and VIII and FR-016–FR-017 (contradicts)
- [X] T136 CRITICAL Page `ListUnstartedIntakesQuery.sql` and `MediaIntake.RecoverAsync` using bounded batches while preserving the per-video scheduling guard and progressing past a failed candidate. Cover recovery beyond the first batch and retry of a failed candidate per Constitution IX, FR-021 and T124 (contradicts)
- [X] T137 Coordinate `CreateAnalysisCommand`, `CreateDetectionJobStep` and archive/delete withdrawal so an analysis request racing with a team archive, match archive or video deletion cannot leave a waiting analysis or an available job for withdrawn footage. Add database-backed tests controlling the transaction order at both analysis creation and first-job creation per FR-026–FR-027, T095 and T102 (partial)
- [X] T138 Extend video deletion and durable object cleanup to cover completed Staff artifact uploads for that video that were never linked to an artifact row, including completion racing with withdrawal. Keep committed artifacts of videos that were only archived, and verify physical cleanup after deleting a video with an unreported completed upload per FR-026, T118 and T121 (partial)
- [X] T139 Make multipart session creation in `UploadSessionService.CreateAsync` recoverable when object storage creates the upload but the session cannot be committed. Ensure interruption and retry leave no untracked multipart uploads, with a RustFS-backed failure regression per FR-019, T073 and T132 (partial)
- [X] T140 Change `AbandonedUploadCleanup.RunOnceAsync` and `ListAbandonedUploadSessionsQuery` so a session whose cleanup fails does not block later eligible sessions and remains retryable on a future sweep. Cover a failed oldest session followed by a successful one per T073, T108 and T132 (partial)
- [X] T141 Enforce the plan's limit of at most two concurrent FFmpeg or ffprobe processes even when `MediaLimits.MaxConcurrentProcesses` is overridden, and verify that an out-of-range setting cannot raise the limit per plan: media constraints, T066 and T075 (contradicts)
- [X] T142 Give coaches an actionable next step in the terminal detection and rendering failure messages in `Analysis.cs`, without claiming that administrators were notified when all have opted out. Verify the failure detail for both job kinds per FR-017, FR-038b and US4/AC4 (partial)

## Phase 15: Convergence

- [X] T143 CRITICAL Extend live Management OpenAPI response verification to the remaining member, team, email delivery, access denial, current-member/settings, and video operations in `Herberger.Platform.ContractTests`. Reuse the contract fixtures to check successful statuses, required headers and body schemas, as well as representative documented validation or conflict responses, per Constitution VII, FR-041 and SC-009 (partial)
- [X] T144 CRITICAL Bound the team roster data returned by `ListTeamsQuery.sql` and the Management team read and mutation responses. Page roster reads or enforce an explicit, documented bound without silently omitting assignments; keep complete coach selection and assigned-coach display in `Teams.tsx`, including members beyond the first member page. Verify large rosters at the contract and UI boundaries per Constitution IX, FR-008, FR-021 and T122 (contradicts)
- [X] T145 CRITICAL Queue video-related artifact cleanup from `DeleteVideoArtifactsCommand.sql` and `MediaEndpoints.cs` without materializing every artifact and completed upload key in application memory. Preserve transactional queueing, retry, and cleanup of unreported uploads, and verify deletion with more keys than one cleanup batch per Constitution IX, FR-026 and T138 (contradicts)
- [X] T146 CRITICAL Extend the performance harness and quickstart with repeatable measurements of acknowledgement and completion for representative Management write actions, and of playback start and seek completion for an accepted video. Keep the existing k6 first-byte check as a separate metric and make the user-facing 100 ms, 1 s and 2 s budgets directly verifiable per Constitution IX, FR-016, SC-005 and SC-006 (partial)
- [X] T147 Coordinate `SettleJobStep` render-job creation with team and match archive in `AnalysisWorkflow.cs`; unlike detection-job creation it does not serialize on the parent rows, so an archive can miss a newly committed render job. Add database-backed tests for both transaction orders and verify the analysis is withdrawn with no available render job per FR-026–FR-027, US4/AC3 and T137 (partial)
- [X] T148 Extend `WorkflowRecoveryTests.cs` to restart with analyses already rendering, failed and withdrawn in addition to the existing stages. Verify existing stage, timestamps and results remain intact, an existing render job resumes within the recovery budget, and terminal analyses do not restart per FR-027, SC-004 and T106 (partial)

## Phase 16: Convergence

- [X] T149 CRITICAL Keep archive and delete withdrawals atomic, but stop `WithdrawAnalysisCommand.sql` and `AnalysisRequests.WakeAsync` from materializing and announcing an unbounded set of withdrawn job IDs on the request path. Use durable state and bounded background reconciliation to finish withdrawn workflows; cover an archive spanning more than one batch and recovery after commit per Constitution IX, FR-021, FR-026 and T125 (contradicts)
- [X] T150 CRITICAL Remove the synchronous global object-deletion drain from both Management delete endpoints in `MediaEndpoints.cs`. Preserve transactional queueing and idempotent physical cleanup, make Management feedback distinguish an accepted deletion from finished storage cleanup, and test that a backlog or slow store does not delay the response and cleanup still retries per Constitution IX, FR-016, FR-026, SC-006 and T121 (contradicts)
- [X] T151 CRITICAL Move `InitializeCommand.AdministratorExistsAsync` and its inline SQL into a co-located Dapper query and embedded SQL file under `Herberger.Platform.Persistence/Members`. Preserve first-administrator validation and idempotent reinitialization with regression coverage per Constitution III, plan: persistence and FR-036 (contradicts)
- [X] T152 Let administrators edit a roster that contains revoked members without having to discover and remove those historical assignments first. Align `Teams.tsx` with the roster replacement rules in `SetTeamCoachesCommand` without allowing new revoked assignments or restoring revoked access, and cover saving an unrelated coach change on an affected team per FR-008, T020 and T144 (partial)
- [X] T153 Change the invitation and Staff Manager revocation notices in `Members.tsx` and `StaffManagers.tsx` to report queueing rather than claim SMTP delivery, and distinguish retryable jobs from final attempts in revocation copy. Update UI tests so queued delivery and retry limits are accurately communicated per FR-016, FR-030 and FR-038a (partial)

## Phase 17: Convergence

- [X] T154 CRITICAL Serialize `JobCoordinator.ClaimAsync` and `RevokeManagerCommand` on the Staff Manager registration and recheck active status inside the claim transaction. Verify both transaction orders against PostgreSQL: revocation either ends the committed claim or prevents it, and no open attempt for a revoked registration remains per Constitution II, FR-028–FR-029, US5/AC2 and T083 (contradicts)
- [X] T155 CRITICAL Keep Manager revocation and immediate invalidation of open attempts atomic, but stop `RevokeManagerCommand.sql` and `JobCoordinator.RevokeManagerAsync` from buffering and settling every attempt and publishing every wake on the Management request path. Use durable state and bounded background recovery to settle attempts, preserve retry limits and send the required emails exactly once at the queue boundary; cover a revocation spanning several batches and a restart after commit per Constitution IX, FR-016, FR-030, FR-038a and T089 (contradicts)
- [X] T156 CRITICAL Process stale claims in bounded batches in `ExpireStaleClaimsCommand.sql` and `ClaimExpiryService`, and replace `JobCoordinator.SettleAsync`'s unbounded `ListAdministratorsQuery` result with bounded or set-based notification queueing. Cover backlog beyond one batch, still-live claims, and one queued notification per eligible administrator per final failure per Constitution IX, FR-030, FR-038a and T082 (contradicts)
- [X] T157 CRITICAL Bound captured stdout and stderr in `FfmpegSupervisor` while continuing to drain both streams and preserving detection of source-read failures. Explicitly handle oversized inspection output and verify a noisy process stays within the capture budget without deadlocking or masking a storage fault per Constitution IX, plan: 1 GiB media budget, T075 and T128 (contradicts)
- [X] T158 Give videos that repeatedly exceed the processing timeout a terminal rejection with a safe reason and an actionable next step. Distinguish persistent inspection or preparation timeouts in `MediaIntakeWorkflow` from transient object-store interruptions that must remain retryable. Add regressions for both outcomes per FR-024–FR-025, US3/AC3 and T128 (partial)
- [X] T159 Extend `e2e/administration.spec.ts` with seeded keyboard-only flows for administrative actions not covered by the member-and-team walkthrough, including Staff Manager registration and revocation, email retry, confirmed media deletion and notification settings. Check dialog focus and final feedback, and run axe on the interaction states rather than only the page shells per FR-015, US2/AC6, SC-007 and T053 (partial)

## Phase 18: Convergence

- [X] T160 CRITICAL Move migration-version reads out of the inline Npgsql commands in `MigrationRunner.GetAppliedVersionAsync` into co-located Dapper queries and embedded SQL under `Herberger.Platform.Persistence`. Keep FluentMigrator responsible for schema changes and retain PostgreSQL-backed coverage of absent, empty, older and current version-table states per Constitution III, plan: persistence and T014 (contradicts)
- [X] T161 CRITICAL Replace the fixed sleeps in `MediaReadTests.A_cancelled_read_stops_the_upstream_request` with a gated transfer and observable upstream connection termination in `TcpRelay`. Verify cancellation stops an in-progress RustFS read before the rest of the payload is forwarded, independent of runner timing, per Constitution VII, FR-023 and T067 (contradicts)
- [X] T162 CRITICAL Distinguish an unavailable or unreadable session response from an actual signed-out state in `session.tsx`, and use the shared pending and final feedback patterns for sign-out in `AppShell.tsx`. Keep the administrator signed in when sign-out fails and show an actionable retry; cover service failure and successful retry with UI tests per Constitution VIII, FR-016–FR-017 and US2/AC5 (contradicts)
- [X] T163 Recover interrupted playback-rendition multipart uploads from `MediaPreparer` and `ObjectStore.PutMultipartFileAsync` when the process stops or the store cannot abort the upload. Ensure resumed intake and video deletion can reclaim incomplete uploads without disrupting an active rendition, with a RustFS-backed restart and cleanup regression per FR-024, FR-026 and T129–T130 (partial)
- [X] T164 Treat a message that MailKit has confirmed accepted by the relay as sent even if SMTP disconnect subsequently fails. Surface the disconnect failure without requeueing the accepted message, keep retrying failures before acceptance, and add an SMTP integration regression per FR-038a and US4/AC6–AC7 (partial)
- [X] T165 Enforce the planned 1 GiB Platform memory budget in `src/platform/deploy/compose.yaml` and make the performance harness record peak container memory and fail on budget violations while serving media and processing representative work, including native FFmpeg processes, per plan: memory constraints and T146 (partial)

## Phase 19: Convergence

- [X] T166 CRITICAL Resolve the committed conflict markers and stale commands in `src/platform/deploy/README.md`. Point operators to the canonical Compose workload and its instructions under `src/platform/deploy/workload/`, move the still-valid memory budget note there, and replace the unqualified "any host" claim with tested-only support language per Constitution IV, FR-045, T048 and T165 (contradicts)
- [X] T167 CRITICAL Replace the six-second sleep after a duplicate outcome in `WorkflowRecoveryTests.cs` with deterministic synchronization on the relevant Workflow Core processing. Verify that only one render job and one detection artifact exist after the duplicate is handled across a restart per Constitution VII, FR-031, US6/AC4 and T106 (contradicts)
- [X] T168 Keep durable cleanup queued by `SettleJobStep` and `FinishIntakeStep` in `Herberger.Platform.Processing/Workflows/`, but let `ObjectDeletionSweeper` perform it without either step awaiting the global queue. Add regression coverage showing analysis and deleted-video intake advance independently of a blocked unrelated deletion, while queued objects are eventually removed per FR-026, FR-027, SC-004 and T150 (partial)
- [X] T169 Show immediate pending feedback and prevent repeat submissions while `SecretDialog` in `StaffManagers.tsx` writes to the clipboard. Preserve accessible success and actionable failure feedback without persisting the secret, and test a deferred clipboard write and retry per FR-016, US2/AC5 and SC-006 (partial)

## Phase 20: Convergence

- [X] T170 CRITICAL Show actionable save failures inside the active team rename and roster dialogs in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx`; the global notice in `AppShell.tsx` sits outside the native modal and is unavailable to assistive technology while it stays open. Preserve field-level validation and verify a non-field failure and keyboard retry without losing edits per Constitution VIII, FR-015–FR-017 and US2/AC5–AC6 (contradicts)
- [X] T171 Coordinate same-part replacements and upload completion in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` so overlapping retries cannot leave the PostgreSQL part ETag out of sync with RustFS or make completion use a superseded ETag. Preserve resumability and add RustFS-backed regressions for concurrent resends and for a resend racing completion per FR-019, T065 and T073 (partial)

## Phase 21: Convergence

- [X] T172 CRITICAL Give stale team rename and roster saves in `src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx` an accessible refresh-and-review path inside the dialog. Reload the current team version and, for roster saves, the current assignments before retrying; retain the administrator's edits without silently overwriting concurrent changes. Cover a stale response followed by keyboard recovery and verify the retry uses the refreshed version per Constitution VIII, FR-017, US2/AC5-AC6 and T170 (contradicts)
- [X] T173 Recover multipart part replacements in `src/platform/src/Herberger.Platform.Api/Uploads/UploadSessionService.cs` when RustFS accepts a replacement but PostgreSQL does not commit its ETag. Preserve T171's serialization and make progress and completion identify a part requiring a resend instead of treating its stale ETag as complete. Add a RustFS-backed regression that interrupts the database write after storage accepts the replacement, then resumes and completes the same upload per FR-019, US3/AC2 and T171 (partial)

## Phase 22: Convergence

- [X] T174 CRITICAL Give stale team archive and member changes in `Teams.tsx` and `Members.tsx` an accessible refresh-and-review path. Reload the affected records, reflect changed or unavailable actions, and require a new confirmation before archiving or revoking. Cover stale responses and keyboard retry with the refreshed version per Constitution VIII, FR-017, US2/AC5–AC6 and T172 (contradicts)
- [X] T175 CRITICAL Keep pending feedback accurate for member actions and email retries in `Members.tsx` and `EmailDeliveries.tsx`. Prevent a second submission from replacing or clearing the first action's pending state or allowing a duplicate request. Cover interactions with two rows and a deferred response per Constitution VIII, FR-016 and US2/AC5 (contradicts)
- [X] T176 Reclaim abandoned playback scratch files left by `MediaPreparer` when the Platform stops before its `finally` block runs. Ensure that restarting the Platform and deleting a video do not leave its abandoned footage on disk, without removing an active rendition or buffering it in memory. Add regression coverage for pre-existing abandoned scratch and active preparation per FR-024, FR-026, T129 and T163 (partial)
- [X] T177 Refresh the affected analysis in `Analyses.tsx` after a successful artifact deletion instead of keeping its old stage and last-change time. Update the active filter when withdrawal moves the analysis out of it, and test that the page reflects the server's new state without a browser reload per FR-011, FR-033, US2/AC5 and T105 (partial)
- [X] T178 Make `EmailDeliveries.tsx` reconcile the active status filter after a retry so a queued delivery no longer appears under Failed deliveries. Preserve the queued confirmation and test both the filtered and unfiltered views per FR-011, FR-038a and T063 (partial)
- [X] T179 Update the performance harness README and `quickstart.md` Compose commands to use the canonical `src/platform/deploy/workload/` stamp and a consistent operator environment. Make the smoke-test status command include the exited `init` service and the memory-check command resolve the running Platform container per plan: performance verification, T146, T165 and T166 (partial)

## Phase 23: Convergence

- [ ] T180 CRITICAL Keep pending Management mutations and their feedback accessible in `components/Dialog.tsx` and the team rename and roster dialogs in `pages/Teams.tsx`. Prevent Cancel and Escape from dismissing a dialog while its video deletion, artifact deletion, Staff Manager revocation or team save is in flight; prevent repeat submission and keep actionable team save failures visible. Cover keyboard dismissal attempts, a deferred response, and failure recovery per Constitution VIII, FR-015–FR-017, US2/AC5–AC6 and T170 (contradicts)
- [ ] T181 Make `AbandonedUploadCleanup.RunOnceAsync` and `ClaimInterruptedUploadCreationCommand.sql` progress past an interrupted creation whose multipart abort fails. Keep failed creation markers durable and retryable, and verify against RustFS that later creation markers and abandoned sessions are cleaned in the same sweep before retrying the failed entry per FR-019, T139 and T140 (partial)
- [ ] T182 Extend `e2e/administration.spec.ts` with keyboard-only coverage of team rename, granting and removing administrator access, viewing claimed-job history, and confirmed artifact deletion. Check focus, the resulting state, and axe on the interaction states per FR-015, US2/AC6, SC-007, T053 and T159 (partial)
- [ ] T183 Reconcile the email retry schedule and attempt count in `EmailDispatcher.cs` with T029 and T036, which describe three delayed retries and three total attempts respectively. Document the agreed limit and verify with `FakeTimeProvider` exactly when an unreachable relay produces a failed delivery that an administrator can retry per FR-038a, T029 and T036 (contradicts)
- [ ] T184 Add a manual acceptance check for SC-008 to `quickstart.md`: the steps in which an administrator, without coaching, invites a member, assigns them to an existing team and later revokes their access, and a results table (date, administrator, combined active time, pass or fail against the three-minute threshold) that reviewers fill in at pull request review. Keep it separate from the automated keyboard check per SC-008, T053 and Principle VII (partial)
