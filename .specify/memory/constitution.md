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
  credentials MUST be scoped to the claimed job. Changes to access control MUST verify that
  unauthorized users and jobs are rejected.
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
  Changes to initialization or migrations MUST verify that readiness stays gated.
- RustFS is the default S3-compatible object store; the Platform MUST access it through the S3
  API so the store remains replaceable.
- Workflow Core MUST stay embedded in the Platform; a separate workflow server, broker, or cache
  MUST NOT be introduced.
- Each Platform stamp serves one club and is deployed with Docker Compose.

Changing any of these boundaries is an architecture change (see Architecture Constraints).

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
- Support is qualified at the Release level (see Development Workflow and Quality Gates), in the
  release checklist `docs/platform-release-checklist.md`; a spec or pull request does not qualify
  a combination.

Rationale: Coaches and contributors run Herberger on their own hardware; overstated support
claims cause failures that the project cannot diagnose remotely.

### V. Reviewable Compliance

- Every spec and plan MUST identify which components and boundaries it affects, and how the
  affected contracts, access controls, initialization behavior, support claims, UX conventions,
  and performance targets are verified. A pull request MUST link the spec it implements, which
  carries this identification.
- Architecture changes MUST be recorded with their rationale and impact before or alongside the
  implementing change.

Rationale: Compliance that is written down can be checked in review instead of rediscovered
after release.

### VI. Code Quality

- Code MUST pass the formatting and analyzer configuration checked into the repository for its
  language; builds MUST treat new analyzer warnings as errors.
- Each module, class, and function MUST have one clear responsibility. Duplicated logic MUST be
  extracted once it appears a third time.
- Public interfaces (Platform HTTP contracts, the Staff SDK, and shared libraries) MUST be
  documented where they are defined.
- Errors MUST be handled explicitly: failures are either recovered with a stated reason or
  surfaced with enough context to diagnose them. Silent catch-and-ignore is prohibited.
- Dead code, commented-out code, and unexplained TODOs MUST NOT be merged.
- Every change MUST be approved by a person who did not author it; for a change an agent
  authored, the approval of the human reviewer counts. This is verified at the Merge level, by
  the review process.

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
- The full automated suite MUST pass; skipping or disabling tests requires a documented
  justification in the pull request.
- Every task in `tasks.md` MUST be completable and verifiable without a person; tasks MUST NOT
  require a human to perform, observe, or time something.
- Success criteria MUST be verifiable by automated tests in a reproducible environment (CI or a
  local Compose stamp). A criterion that only a person can verify, such as a timed or unassisted
  usability walkthrough, a review with assistive technology, or a measurement on a club's own
  hardware or network, MUST state why no automated check suffices and MUST be written as a
  release acceptance check in the spec's `quickstart.md`, with the steps and a results table. It
  is carried out at the Release level, never blocks a merge, and never replaces the automated
  tests this principle requires.

Rationale: Components run on hardware the project does not control; automated evidence is the
only scalable way to know a change works before it reaches a club. A task that needs a person
cannot be finished or verified by whoever implements it, and a merge that waits for a person
stalls every change; human judgment is gathered once per release, where it covers everything
the release ships.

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
  keyboard operability and sufficient contrast. The merge evidence is automated: accessibility
  scans of each changed surface (for example axe) and keyboard-only end-to-end tests. A review
  with assistive technology is a release acceptance check (Principle VII).

Rationale: Coaches and club administrators use Herberger occasionally and under time pressure;
predictable behavior reduces errors and support effort.

### IX. Performance Requirements

- Every spec that affects user-facing latency, processing throughput, or resource use MUST
  state measurable performance targets for the affected flows against a reference environment
  that automated tests can reproduce (for example a Compose stamp with a defined network
  profile), and changes to those flows MUST include an automated measurement showing the targets
  are still met. A measurement on a club's own hardware or network is a release acceptance check
  (Principle VII).
- Interactive Client and Management Web UI actions MUST acknowledge input within 100 ms and
  SHOULD complete within 1 s; work that cannot meet this MUST move to background processing
  with progress feedback (Principle VIII).
- Platform endpoints MUST NOT load unbounded result sets; collections MUST be paginated or
  streamed, and media MUST be streamed rather than buffered in full.
- Staff jobs MUST declare their expected resource needs (CPU, memory, GPU) and MUST fail with a
  clear error rather than degrade silently when those needs are not met.
- A change that regresses a stated target requires an approved justification in Complexity
  Tracking.

Rationale: Clubs run Herberger on modest, self-managed hardware; explicit budgets keep the
product usable without requiring operators to scale infrastructure.

## Architecture Constraints

- The [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) is the source
  of truth for runtime target matrices and selected implementation technologies. This
  constitution governs boundaries and process; it does not duplicate those details.
- Selected technologies are commitments for design, not qualification claims (Principle IV).
- Unselected implementation details remain open and MUST NOT be treated as mandated by this
  constitution, including: the Client camera-normalization encoder, detector/model
  implementations, the rendering framework, and the allowlist-based HTML sanitizer.
- An architecture change is a change to a boundary in Principles I or III, the selection of an
  open item, or the replacement of a selected technology. It MUST be recorded under Principle V
  and approved by a repository maintainer before the implementing change merges.
- Every folder under `src/` except `src/shared` is a building block. Its toolchain setup, build
  and checks, and tests MUST live in `src/<block>/actions/prepare`, `build`, and `test`, and each
  MUST be runnable on its own, so that any pipeline only invokes them and changing how a block is
  built or tested changes only the block.

## Development Workflow and Quality Gates

Each gate references the rules it checks; the rules themselves are stated once, above.

Every rule is verified at exactly one level:

- **CI**: automated builds, analyzers, and tests.
- **Documents**: the spec, plan, and tasks, checked by the plan's Constitution Check and by
  convergence.
- **Merge**: the pull request review (Principle VI's independent approval, and blocking merges
  that violate a principle).
- **Release**: the release checklist (Principle IV's qualified combinations and the release
  acceptance checks of Principle VII).

Assessment of a single spec, including convergence, covers only CI and Documents rules; Merge
and Release rules are not assessed per spec.

- **Spec**: affected components and boundaries identified (V); UX and performance expectations
  stated, with performance targets against a reproducible reference environment (VIII, IX);
  human-only success criteria written as release acceptance checks with their reason (VII).
- **Plan**: the Constitution Check against Principles I–IX passes before design and again after
  design; deviations and trade-offs are recorded in Complexity Tracking (Governance).
- **Tasks**: every task is completable and verifiable without a person (VII).
- **Merge**: formatting, analyzers, and the full automated test suite pass (VI, VII); the
  verification stated under Principle V is present in the spec and plan; the change is approved
  by a person who did not author it (VI). Reviewers MUST block merges that violate a principle
  without an approved exception.
- **Release**: the tested combinations are published (IV), and the release acceptance checks of
  every spec the release includes are carried out and recorded in the release checklist (VII).

## Governance

- This constitution supersedes other project practices where they conflict.
- Amendments are proposed by pull request that edits this file, states the rationale and impact,
  and updates the version. Amendments MUST be approved by a repository maintainer before merge.
- Versioning follows semantic versioning:
  - MAJOR: removal or backward-incompatible redefinition of a principle or governance rule.
  - MINOR: a new principle or section, or materially expanded guidance.
  - PATCH: clarifications and wording fixes with no change in meaning.
- When principles conflict, security and data protection (Principle II) take precedence,
  followed by correctness verified by tests (Principle VII), then user experience
  (Principle VIII), then performance (Principle IX). The chosen trade-off MUST be documented.
- Prefer the simplest option that satisfies all principles. Any deviation or additional
  complexity MUST be justified in the plan's Complexity Tracking with the simpler alternative
  that was rejected.
- A principle MUST NOT be waived silently. A temporary exception requires maintainer approval,
  a tracked follow-up issue, and a stated removal condition.

**Version**: 1.0.0 | **Ratified**: 2026-12-31 | **Last Amended**: 2026-12-31
