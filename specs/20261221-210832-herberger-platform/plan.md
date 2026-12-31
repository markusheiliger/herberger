# Implementation Plan: Herberger Platform

**Branch**: `20261221-210832-herberger-platform` | **Date**: 2026-12-21 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/20261221-210832-herberger-platform/spec.md`

## Summary

Build the Herberger Platform, the single authority for one club's data, access, media and
durable processing state. It is a Linux ASP.NET Core application on .NET 10 LTS that:

- **Serves the Management Web UI**: a React, TypeScript and Vite single-page app for club
  administration.
- **Exposes versioned HTTPS interfaces**: for the desktop Client and Staff, published as
  OpenAPI contracts in `src/shared/platform-api`.
- **Stores media privately and streams it**: data in PostgreSQL (Dapper with CQRS), media in
  RustFS through the S3 API, and authorized, seekable reads proxied through YARP.
- **Coordinates analysis**: detection, then rendering, through embedded Workflow Core.
  Platform-owned claim, expiry and retry rules apply: 5 minutes without progress, at most
  3 attempts.
- **Inspects and prepares media**: `ffprobe` and FFmpeg check each upload and create a
  playback rendition.
- **Sends email through an outbox**: notifications follow the clarified triggers.
- **Deploys as one Docker Compose stamp per club**: a one-shot `initialize` step must succeed
  before the Platform reports ready.

This plan was revised after a first implementation of the spec, which was not merged. Its
convergence rounds refined the contracts and data model below, and they showed which design
questions the spec leaves open and which rules every endpoint and screen must follow from the
start. Research R17 records the decisions on those questions, and R18 the cross-cutting rules.

## Technical Context

**Language/Version**: C# on .NET 10 LTS (ASP.NET Core). TypeScript in strict mode for the
Management Web UI.

**Primary Dependencies**:
- **Hosting**: ASP.NET Core with Identity's core services and custom Dapper stores (research
  R2); YARP `IHttpForwarder` (R6).
- **Processing**: Workflow Core with PostgreSQL persistence (R7); `ffprobe` and FFmpeg in the
  Platform image (R10).
- **Data and storage**: Dapper and Npgsql; FluentMigrator (R12); AWSSDK.S3 (R5).
- **Email**: MailKit and Fluid (R11).
- **Development**: Aspire (AppHost and ServiceDefaults with OpenTelemetry).
- **Observability**: OpenTelemetry logs, metrics and traces with W3C Trace Context; JSON logs on
  standard output by default, OTLP export only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (R13,
  R19).
- **Web UI**: React, React Router and Vite (R14).

**Storage**: PostgreSQL (`app` and `wfc` schemas) and RustFS as the default
S3-compatible store, with a private bucket ([data model](data-model.md)).

**Testing**: xUnit v3 with Testcontainers (PostgreSQL and RustFS) and `WebApplicationFactory`;
OpenAPI drift and response-schema contract tests; `FakeTimeProvider`; Vitest and Testing
Library; Playwright with axe; k6 for performance budgets, with Toxiproxy applying the reference
network profiles to media checks (R15, R16).

**Target Platform**: A Linux container image, deployed with Docker Compose (one stamp per
club). No host operating system or CPU architecture is claimed as supported (FR-045).

**Project Type**: A web service plus a single-page app it serves, with published HTTP
contracts.

**Performance Goals**:
- **Responsiveness**: Management Web UI acknowledges input within 100 ms; 95% of actions
  complete within 1 s.
- **Media**: first byte of a range read within 500 ms; playback or seek starts within 2 s; both
  under each reference network profile, wired club LAN and club Wi-Fi (R16).
- **Recovery**: workflows resume within 60 s of readiness.

**Constraints**:
- **Memory**: the Platform container uses at most 1 GiB, with at most 2 FFmpeg or `ffprobe`
  processes at a time.
- **Bounded work**: no unbounded lists or full-file buffering.
- **Footprint**: no separate UI container, workflow server, broker or cache.
- **Secrets**: supplied only through key-per-file files.

**Scale/Scope**: Planning baselines of up to 50 teams, 500 members and 10 concurrently active
Staff Managers per stamp; videos up to 20 GiB and 4 hours. The deliverables are eight
production/development .NET projects, a separate React/Vite Management Web UI, three .NET
test projects, two shared OpenAPI contracts and a Compose stamp.

All Technical Context items are resolved; none still needs clarification. See
[research.md](research.md) R1–R19.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Assessment | Result |
|---|---|---|
| I. Component Boundaries | **Platform** work only. The Management Web UI is served by the Platform (FR-014). Detection and rendering stay in Staff Containers, and camera normalization stays in the Client (FR-024, FR-032). AppHost starts no Staff or Client resources. | Pass |
| II. Platform-Enforced Access | **Authenticated HTTPS only**. Each request is re-checked for the member, Manager or job credential (R2, R3). Job credentials are bound to one attempt. **Private media**: media reads are authorized and proxied, and object-store URLs never leave the Platform (R6). **Isolated storage**: PostgreSQL and RustFS have no host ports. **Secrets**: key-per-file only (R9). | Pass |
| III. Explicit Persistence and Deployment | **Stack**: PostgreSQL with Dapper and CQRS (R12), FluentMigrator in the one-shot `initialize` step that gates readiness (R8), RustFS through the S3 API only, and Workflow Core embedded (R7). **Deployment**: one Compose stamp per club. Workflow Core's PostgreSQL provider uses EF Core internally; this is a library dependency, not Platform data access. | Pass |
| IV. Qualified Support Claims | **No support claims**: no host OS, CPU or GPU support is claimed. Releases publish the combinations they tested (FR-045); a release qualification run belongs to the release, not to this feature (R17). **Compatibility test**: Workflow Core on .NET 10 is verified by a test before it is relied on (R7 risk). | Pass |
| V. Reviewable Compliance | **Affected scope**: the spec lists the affected components and boundaries. **Verification**: contracts, access control, initialization and support claims each have stated checks (FR-041 to FR-045; [quickstart](quickstart.md)). **Layout extension**: the three new projects are recorded in R1. | Pass |
| VI. Code Quality | **Build checks**: analyzers with warnings as errors, `.editorconfig`, `dotnet format`, ESLint, Prettier and `tsc` (R15). One area per project (R1). **Documentation**: contracts are documented where they are defined (OpenAPI). **Errors**: handled through problem documents (R13). | Pass |
| VII. Testing Standards | **Real dependencies**: unit tests for domain rules; integration tests against real PostgreSQL and RustFS. **Contract tests** for every interface another component consumes (Client, Staff and Management APIs). **Deterministic**: tests use `FakeTimeProvider` and no external network. **Before merge**: the full suite passes; every check runs through `src/platform/actions/{prepare,build,test}`, on its own or in any pipeline (R15). **Tasks** are completable without a person; SC-002, the assistive-technology review of SC-007 and SC-008 are release acceptance checks ([quickstart](quickstart.md) §7), each stating why a person is needed, carried out at the Release level and never blocking a merge; R17 states the automated evidence before merge. The full integration suite must finish within its time budget (R17). | Pass |
| VIII. User Experience Consistency | **Shared conventions**: `docs/ux-conventions.md` defines terms and patterns shared with the Client (R14). **UX targets**: immediate feedback and final states, WCAG 2.2 AA checked with axe on every page, a keyboard-only test of every administrative task in the default test suite, and user-safe error text (FR-015 to FR-017; R18). | Pass |
| IX. Performance Requirements | **Targets** stated above and measured automatically with k6 and Playwright timings, failing the test run when missed; media targets under both reference network profiles on the Compose stamp (R15, R16). **Bounded work**: lists use keyset pagination with at most 100 items; media streams. **Job resources**: jobs declare CPU, memory and GPU needs, and unmet needs fail explicitly (FR-028a). **Club network**: media latency on a club's own network is a release acceptance check (quickstart §8, R17), never a merge gate. | Pass |
| X. Simplicity | **No speculative structure**: every project, endpoint and setting serves a requirement in this spec. **Direct use**: ASP.NET Core, Identity (with Dapper stores), YARP, Workflow Core and AWSSDK.S3 are used directly; the Dapper command and query classes are the structure Technology Constraints prescribes. **One model per concept**: Domain entities are the single model; Persistence maps rows straight to them, and API request and response types exist only at the HTTP boundary (Principle I). **Additional projects**: Domain, Processing and Email are justified in Complexity Tracking. | Pass |
| XI. Observability | **Structured logs**: OpenTelemetry logs, metrics and traces through ServiceDefaults, written as JSON to standard output and exported over OTLP only when the operator configures an endpoint, with secrets and tokens redacted (R9, R13, R18). **Correlation**: W3C Trace Context; each job attempt has a trace ID that the claim returns and that the Staff Manager and job send on every Staff API call, so Platform and Staff entries share one ID (contracts/staff-api.md). **Health**: `/health/live` and `/health/ready`, readiness gated on initialization (FR-039). **Job diagnosis**: an attempt's failure reason, its admin-only log artifact and its history (events, progress reports grouped into one entry, and rejected calls grouped by error type) are readable in Management without shell access to the Staff machine or the stamp's host (FR-033, research R19). | Pass |
| Technology Constraints | PostgreSQL, Dapper with CQRS, FluentMigrator, RustFS, Workflow Core, Compose with key-per-file secrets and a Linux image, and OpenTelemetry with W3C Trace Context, as recorded. Workflow Core's PostgreSQL provider uses EF Core internally; this is a library dependency, not Platform data access. | Pass |

**Post-design re-check** (after Phase 1): **Pass**. The [data model](data-model.md) and
[contracts](contracts/) introduce no new service, store or component dependency, and keep
`src/shared` limited to contracts. The [operations contract](contracts/operations.md) adds no
container beyond the four documented ones. The only layout change is the three libraries from
R1, which extend the existing one-area-per-project pattern. The R17 decisions and R18 rules
change contract details and add the `sending` email state, but no service, store or
dependency. Simplicity (X) holds: the three new libraries are justified in Complexity Tracking.
Observability (XI) adds the attempt trace ID, the admin-only `job-log` artifact and the attempt
history with progress reports grouped on the attempt and grouped
rejections from the job or the claim-holding Manager (research R19) to the data model and the Staff and Management
contracts, and an optional OTLP endpoint to the operations contract (R13), but no service or
store.

## Project Structure

### Documentation (this feature)

```text
specs/20261221-210832-herberger-platform/
├── plan.md              # This file
├── research.md          # Phase 0 decisions R1–R19
├── data-model.md        # Entities, states and authorization rules
├── quickstart.md        # Validation guide
├── contracts/
│   ├── http-conventions.md  # Auth, errors, paging, uploads, media reads, health
│   ├── client-api.md        # /api/client/v1 (shared)
│   ├── staff-api.md         # /api/staff/v1 (shared)
│   ├── management-api.md    # /api/management/v1 (Platform-internal)
│   └── operations.md        # Compose stamp, secrets, initialize, readiness
├── checklists/
│   └── requirements.md
└── tasks.md             # Phase 2 output (/speckit-tasks)
```

### Source Code (repository root)

```text
Directory.Build.props                 # nullable, analyzers, warnings as errors (R15)
Directory.Packages.props              # central package versions
.editorconfig
global.json                           # .NET 10 SDK
docs/
└── ux-conventions.md                 # Shared Client / Web UI conventions (R14)
src/
├── shared/platform-api/
│   ├── client.v1.openapi.yaml
│   └── staff.v1.openapi.yaml
└── platform/
    ├── Herberger.Platform.slnx
    ├── actions/{prepare,build,test}/            # Toolchain, build and checks, tests; each runs on its own
    ├── src/
    │   ├── Herberger.Platform.AppHost/          # Aspire: postgres, rustfs, initialize, api, vite
    │   ├── Herberger.Platform.ServiceDefaults/  # OpenTelemetry, health checks
    │   ├── Herberger.Platform.Api/              # Endpoints, auth, problem documents,
    │   │                                        # YARP media reads, UI hosting, `initialize` mode
    │   │   └── openapi/management.v1.openapi.yaml  # Platform-internal Management API contract
    │   ├── Herberger.Platform.ManagementUi/     # React + TypeScript + Vite; builds into Api wwwroot
    │   ├── Herberger.Platform.Domain/           # NEW: entities, state machines, access and
    │   │                                        # notification rules
    │   ├── Herberger.Platform.Processing/       # NEW: Workflow Core workflows, claims and expiry,
    │   │                                        # ffprobe/FFmpeg supervision
    │   ├── Herberger.Platform.Email/            # NEW: outbox dispatcher, MailKit, Fluid templates
    │   ├── Herberger.Platform.Persistence/      # Dapper commands and queries with embedded .sql,
    │   │                                        # FluentMigrator migrations, Data Protection keys
    │   └── Herberger.Platform.Storage/          # AWSSDK.S3: multipart uploads, presigning, bucket
    ├── deploy/
    │   └── workload/
    │       ├── compose.yaml                     # platform, init, postgres, rustfs
    │       └── README.md                        # Operator steps, secrets, configuration
    └── tests/
        ├── unit/Herberger.Platform.UnitTests/
        ├── integration/Herberger.Platform.IntegrationTests/   # + performance/ k6 scripts
        └── contract/Herberger.Platform.ContractTests/
```

**Structure Decision**: Keep the existing `src/platform` layout from
[Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md) and add
three single-area libraries: Domain, Processing and Email (research R1). Update the READMEs
in `src/platform/src` and `src/platform/README.md` to list them.

**Dependency direction**:
- `Api` → Domain, Processing, Email, Persistence, Storage and ServiceDefaults.
- `Processing` and `Email` → Domain, Persistence and Storage.
- `Persistence` and `Storage` → Domain.
- `Domain` → nothing.

The shared contracts in `src/shared/platform-api` are YAML files and are not referenced as
code by the Platform; contract tests read them. Repository-level build files are added only
because this is the first code in the repository; the Client and Staff will reuse them.

## Complexity Tracking

| Addition | Why needed | Simpler alternative rejected because |
|---|---|---|
| `Herberger.Platform.Domain` project | Access, state and notification rules must be unit-tested without infrastructure (Principle VII) and shared by Api, Processing and Email. | Keeping them in `Api`: Processing and Email would then depend on the web host, and the rules could not be tested in isolation. |
| `Herberger.Platform.Processing` project | Workflows, claim expiry and FFmpeg supervision are one area that runs in the background, separate from HTTP handling. | Keeping them in `Api`: one project would own HTTP and background processing, two responsibilities (Principle VI, `src/platform/src/README.md`). |
| `Herberger.Platform.Email` project | The outbox dispatcher, MailKit and templates are one area used by Api and Processing. | Keeping it in `Persistence` or `Api`: either would gain a second responsibility (Principle VI) and a MailKit dependency it does not otherwise need. |
