<!--
Sync Impact Report
==================
Version change: (unfilled template) → 1.0.0
Bump rationale: Initial ratification; all principles and sections defined for the first time.

Modified principles (template placeholder → new title):
- [PRINCIPLE_1_NAME] → I. Component Boundaries
- [PRINCIPLE_2_NAME] → II. Platform-Enforced Access
- [PRINCIPLE_3_NAME] → III. Explicit Persistence and Deployment
- [PRINCIPLE_4_NAME] → IV. Qualified Support Claims
- [PRINCIPLE_5_NAME] → V. Reviewable Compliance

Added sections:
- Architecture Constraints (from [SECTION_2_NAME])
- Development Workflow and Quality Gates (from [SECTION_3_NAME])
- Governance (filled)

Removed sections: none

Templates reviewed (read constitution at runtime; not modified by this command):
- .specify/templates/plan-template.md — Constitution Check gate derives from this file ✅ no edit needed
- .specify/templates/spec-template.md ✅ no edit needed
- .specify/templates/tasks-template.md ✅ no edit needed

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

- Plans MUST pass the Constitution Check against Principles I–V before design work and again
  after design.
- Any deviation MUST be justified in the plan's Complexity Tracking with the simpler alternative
  that was rejected.
- Changes to Platform interfaces MUST include contract verification for affected callers.
- Changes to access control MUST include verification that unauthorized users and jobs are
  rejected.
- Changes to initialization or migrations MUST verify that Platform readiness stays gated on
  successful initialization.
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

**Version**: 1.0.0 | **Ratified**: 2026-12-15 | **Last Amended**: 2026-12-15
