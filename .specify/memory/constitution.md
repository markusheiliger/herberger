<!--
Sync Impact Report
==================
Version change: 1.4.0 → 2.0.0
Bump rationale: MAJOR. A governance rule is removed: specs that change `.github/workflows/` no
longer have to be implemented locally, because that rule described a tooling limitation, not a
guardrail. The constitution now states outcomes that can be verified locally instead of naming
CI, workflows, or automation internals.

Modified principles:
- VII. Testing Standards: the full suite must pass before merge (no longer "in CI"); the task rule
  applies to every task without naming automated implementation, converge, or test-failure
  analysis; rationale reworded accordingly.

Added sections: none.

Modified sections:
- Development Workflow and Quality Gates: formatting, analyzers, and tests must pass before merge
  (no longer "in CI"); building-block steps in src/<block>/actions/ must be runnable on their own
  so any pipeline only invokes them, without naming a build workflow; the rule on specs changing
  `.github/workflows/` is removed.

Removed sections: none

Templates reviewed (read constitution at runtime; not modified by this command):
- .specify/templates/plan-template.md: Constitution Check derives from this file ✅ no edit needed
- .specify/templates/spec-template.md ✅ no edit needed
- .specify/templates/tasks-template.md ✅ no edit needed

Deferred TODOs: none
-->

# Herberger Constitution

## Core Principles

### I. Component Boundaries

Herberger consists of five components with fixed responsibilities. Every change MUST keep work
inside the component that owns it.

- The **Client** (desktop) is the coach's workplace for match preparation, video and analysis
  review, and team presentation. It MUST NOT own authoritative club data or workflow state.
- The **Management Web UI** is the browser-based club-administration surface. In production it
  MUST be served by the Platform and MUST NOT be deployed as a separate service or container.
- The **Platform** is the single authority for club data, access, media, and durable workflow
  state, and coordinates all processing work.
- The **Staff Manager** discovers and claims work from the Platform and supervises Linux Staff
  Containers through the Docker Engine API. It MUST NOT perform video processing and MUST NOT
  invoke the Docker CLI as a subprocess.
- **Staff Containers** (Detector, Render) perform only their assigned job, and MUST communicate
  with the Platform through the shared, synchronous Python Staff SDK.

Rationale: Clear ownership keeps the Client replaceable, keeps state consistent in one place,
and lets untrusted-hardware compute stay narrowly scoped.

### II. Platform-Enforced Access

- The Client, Management Web UI, Staff Manager, and Staff Containers MUST reach the Platform only
  through authenticated HTTPS interfaces.
- Every request MUST be authorized against the calling user's or job's permissions; Staff
  credentials MUST be scoped to the claimed job.
- Media and artifacts MUST be stored privately, and reads MUST be mediated by the Platform.
- Clients and Staff MUST NOT receive direct access to PostgreSQL or the object store.
- Deployment secrets MUST NOT be committed to source control; they MUST be supplied at runtime
  (for Compose, via key-per-file secrets).

Rationale: Trusted contributors run Staff on their own machines, so the Platform boundary is the
only reliable place to enforce club data protection.

### III. Explicit Persistence and Deployment

- PostgreSQL MUST hold application metadata and durable workflow state.
- Platform data access MUST use Dapper with CQRS-style commands and queries.
- Application schema changes MUST be delivered as FluentMigrator migrations.
- Platform readiness MUST be gated on successful one-shot initialization, including migrations.
- RustFS is the default S3-compatible object store; the Platform MUST access it through the S3
  API so the store remains replaceable.
- Workflow Core MUST stay embedded in the Platform; a separate workflow server, broker, or cache
  MUST NOT be introduced without architecture review.
- Each Platform stamp serves one club and is deployed with Docker Compose.

Any change to these boundaries MUST pass explicit architecture review (see Governance).

Rationale: A small, explicit deployment footprint is operable by club-level operators and keeps
state recovery predictable.

### IV. Qualified Support Claims

- The documented OS, CPU-architecture, and Docker combinations are initial targets, not verified
  support. Documentation and release notes MUST NOT describe a combination as supported until it
  has been tested.
- Each release MUST publish the exact combinations it tested.
- GPU access, workload compatibility, and unattended Docker availability MUST each be qualified
  separately; headless operation alone MUST NOT be presented as establishing any of them.
- Documents and artifacts MUST NOT imply that the architecture is implemented or qualified
  beyond what has actually been built and tested.

Rationale: Coaches and contributors run Herberger on their own hardware; overstated support
claims cause failures that the project cannot diagnose remotely.

### V. Reviewable Compliance

- Every spec, plan, and pull request MUST identify which components and boundaries it affects.
- Each MUST state how relevant contracts, access controls, initialization behavior, and support
  claims will be verified.
- Material architecture changes MUST be recorded with their rationale and impact before or
  alongside the implementing change.

Rationale: Compliance that is written down can be checked in review instead of rediscovered
after release.

### VI. Code Quality

- Code MUST follow the formatting and analyzer configuration checked into the repository for its
  language; builds MUST treat new analyzer warnings as errors.
- Each module, class, and function MUST have one clear responsibility. Duplicated logic MUST be
  extracted once it appears a third time.
- Public interfaces (Platform HTTP contracts, the Staff SDK, and shared libraries) MUST be
  documented where they are defined.
- Errors MUST be handled explicitly: failures are either recovered with a stated reason or
  surfaced with enough context to diagnose them. Silent catch-and-ignore is prohibited.
- Dead code, commented-out code, and unexplained TODOs MUST NOT be merged.
- Every change MUST be reviewed by someone other than its author before merge.

Rationale: Herberger is maintained by a small group of contributors; consistent, readable code
keeps changes cheap and reviews meaningful.

### VII. Testing Standards

- Every behavior change MUST ship with automated tests that fail without the change and pass
  with it. Bug fixes MUST include a regression test.
- Unit tests MUST cover domain logic in isolation. Integration tests MUST cover Platform
  persistence (PostgreSQL, migrations), object-store access, and Staff SDK interaction against
  real or containerized dependencies, not mocks of those dependencies.
- Contract tests MUST verify every Platform interface consumed by another component.
- Tests MUST be deterministic: no reliance on wall-clock time, test order, or external network
  services. A flaky test MUST be fixed or quarantined with a tracked issue before further merges
  to the affected area.
- The full automated suite MUST pass before merge; skipping or disabling tests requires a
  documented justification in the pull request.
- Every task in `tasks.md` MUST be completable and verifiable without a person; tasks MUST NOT
  require a human to perform, observe, or time something.
- Success criteria that only a person can verify, such as timed or unassisted usability
  walkthroughs, MUST be written as manual acceptance checks in the spec's `quickstart.md`, with the
  steps and a results table. They are carried out during pull request review before merge, not as
  implementation tasks.
- A manual acceptance check never replaces the automated tests this principle requires as
  evidence of behavior.

Rationale: Components run on hardware the project does not control; automated evidence is the
only scalable way to know a change works before it reaches a club. A task that needs a person
cannot be finished or verified by whoever implements it, so human judgment is gathered once, at
review, where a person is present.

### VIII. User Experience Consistency

- The Client and the Management Web UI MUST each follow one shared set of interaction patterns,
  terminology, and visual conventions; a new pattern MUST NOT be introduced where an existing
  one fits.
- Domain terms (club, team, match, job, artifact, and similar) MUST be used identically across
  UI text, API contracts, and documentation.
- Every user-initiated action MUST give visible feedback; long-running work (uploads, processing
  jobs, renders) MUST show progress and a final success or failure state.
- Error messages shown to users MUST state what happened and what the user can do next, and
  MUST NOT expose stack traces, internal identifiers, or other users' data.
- User-facing features MUST meet WCAG 2.2 Level AA for the surfaces they change, including
  keyboard operability and sufficient contrast.

Rationale: Coaches and club administrators use Herberger occasionally and under time pressure;
predictable behavior reduces errors and support effort.

### IX. Performance Requirements

- Every spec that affects user-facing latency, processing throughput, or resource use MUST
  state measurable performance targets for the affected flows.
- Interactive Client and Management Web UI actions MUST acknowledge input within 100 ms and
  SHOULD complete within 1 s; work that cannot meet this MUST move to background processing
  with progress feedback (Principle VIII).
- Platform endpoints MUST NOT load unbounded result sets; collections MUST be paginated or
  streamed, and media MUST be streamed rather than buffered in full.
- Staff jobs MUST declare their expected resource needs (CPU, memory, GPU) and MUST fail with a
  clear error rather than degrade silently when those needs are not met.
- A change that regresses a stated target MUST NOT merge without an approved justification in
  the plan's Complexity Tracking.

Rationale: Clubs run Herberger on modest, self-managed hardware; explicit budgets keep the
product usable without requiring operators to scale infrastructure.

## Architecture Constraints

- The [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) is the source of truth for runtime target matrices and
  selected implementation technologies. This constitution governs boundaries and process; it
  does not duplicate those details.
- Selected technologies are commitments for design, not qualification claims.
- Unselected implementation details remain open and MUST NOT be treated as mandated by this
  constitution, including: the Client camera-normalization encoder, detector/model
  implementations, the rendering framework, and the allowlist-based HTML sanitizer.
- Selecting one of these open items, or replacing a selected technology, is an architecture
  change under Principle V.

## Development Workflow and Quality Gates

- Plans MUST pass the Constitution Check against Principles I–IX before design work and again
  after design.
- Any deviation MUST be justified in the plan's Complexity Tracking with the simpler alternative
  that was rejected.
- Changes to Platform interfaces MUST include contract verification for affected callers.
- Changes to access control MUST include verification that unauthorized users and jobs are
  rejected.
- Changes to initialization or migrations MUST verify that Platform readiness stays gated on
  successful initialization.
- Changes MUST pass formatting, analyzers, and the full automated test suite before merge.
- Reviewers MUST carry out a spec's manual acceptance checks in `quickstart.md` and record their
  results before merge (Principle VII).
- Every folder under `src/` except `src/shared` is a building block. Its toolchain setup, build
  and checks, and tests MUST live in `src/<block>/actions/prepare`, `build`, and `test`, and each
  MUST be runnable on its own, so that any pipeline only invokes them and changing how a block is
  built or tested changes only the block.
- User-facing changes MUST be checked against the shared UX conventions and accessibility
  requirements of Principle VIII.
- Changes to flows with stated performance targets MUST include a measurement showing the
  targets are still met.
- Reviewers MUST block merges that violate a principle without an approved justification.

## Governance

- This constitution supersedes other project practices where they conflict.
- Amendments are proposed by pull request that edits this file, states the rationale and impact,
  and updates the version. Amendments MUST be approved by a repository maintainer before merge.
- Versioning follows semantic versioning:
  - MAJOR: removal or backward-incompatible redefinition of a principle or governance rule.
  - MINOR: a new principle or section, or materially expanded guidance.
  - PATCH: clarifications and wording fixes with no change in meaning.
- Compliance is reviewed on every spec, plan, and pull request through the gates above.
- Technical decisions and implementation choices MUST be justified against these principles:
  - Specs MUST state UX and performance expectations; plans MUST show how the design meets
    Principles VI–IX and record any trade-off between them.
  - When principles conflict, security and data protection (Principle II) take precedence,
    followed by correctness verified by tests (Principle VII), then user experience
    (Principle VIII), then performance (Principle IX). The chosen trade-off MUST be documented.
  - Prefer the simplest option that satisfies all principles; additional complexity MUST be
    justified in Complexity Tracking with the simpler alternative that was rejected.
  - A principle MUST NOT be waived silently. A temporary exception requires maintainer approval,
    a tracked follow-up issue, and a stated removal condition.

**Version**: 2.0.0 | **Ratified**: 2026-12-15 | **Last Amended**: 2026-12-23
