# Feature Specification: Source Layout by Building Block

**Feature Branch**: `main` (no feature branch created)

**Created**: 2026-12-21

**Status**: Implemented

**Input**: User description: "Define the internal folder structure under src/ so the monorepo reflects the solution's three building blocks. This builds on and supersedes specs/20261216-221706-organize-source-folders, which only defined the top-level folders and was never implemented. Building blocks: src/platform: a .NET (C#) Aspire solution. It is home to the React-based admin web UI, the REST API backend, the database, and S3-compatible object storage. Aspire orchestrates these resources for local development. src/client: a React-based Electron app that serves as the coach's workspace. src/staff: the analytics manager and the container definitions for the platform's distributed analytics system. Requirements: Each building block has a clear, conventional layout for its technology. Within each block, deployable apps, shared libraries, tests and infrastructure/container definitions are easy to tell apart. Ownership of the admin UI, REST API, persistence/migrations, storage integration, Aspire orchestration and shared contracts within platform is obvious from the folder layout. Within staff, the analytics manager is kept separate from the individual analytics container definitions. Adding a new analytics container follows a repeatable pattern. Contracts and code shared between blocks (for example API contracts the client and staff consume) live in a defined place. The layout must not encourage blocks to reach into each other's internals, in line with the constitution's Component Boundaries principle. Every block has a defined home for tests that is consistent with the constitution's Testing Standards. Every folder has a short README explaining its purpose. The root README links to an overview of the full src/ layout. Scope is folder structure, placeholder files and documentation only. No application code, project scaffolding, build pipelines or deployments."

## Dependencies

None

## Supersedes

- [Organize Source Folders](../20261216-221706-organize-source-folders/spec.md): never implemented

### Carried-forward decisions

This specification carries forward the superseded spec's settled decisions:

- `src` has exactly three building-block folders: `client`, `platform`, and `staff`. This
  specification adds a fourth, non-building-block folder, `src/shared`, for cross-block
  contracts (see Clarifications).
- The Management Web UI belongs under `src/platform` and is served by the Platform in
  production; it is not a separately deployed service.
- `src/staff` separates the Staff Manager, the shared Staff SDK, and the Staff Containers, with
  Detector and Render as distinct containers.

## Clarifications

### Session 2026-12-21

- Q: Where should contracts shared between building blocks live, such as the Platform API definitions that the Client and Staff use? → A: In a fourth top-level `src/shared` folder that all blocks may depend on.
- Q: Where should each building block keep its tests: in one dedicated tests folder per block, or next to the project they test? → A: One `tests` folder per block, split into unit, integration and contract tests, separate from its apps and libraries.
- Q: Should `src/shared` hold only contracts, or also reusable code such as UI components and domain types used by both the Client and the Management Web UI? → A: Contracts only; UI components and domain logic stay inside each block.
- Q: Should the Platform's local development orchestration also start the Staff Manager and analytics containers, or should Staff run independently during local development? → A: Staff runs independently; Platform orchestration covers only the Management Web UI, REST API, database and object storage.

### Session 2026-12-22

- Q: Must JavaScript/TypeScript projects whose test toolchain expects tests next to the code (Vitest component tests, Playwright suites) also move their tests into the block's `tests` folder? → A: No. Those tests stay in the project folder, following the toolchain's convention, and the block's `tests` README points to them.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Know Where New Work Belongs (Priority: P1)

As a contributor, I want each building block's folder to show where its apps, shared
libraries, tests, and infrastructure definitions go, so I can place new work correctly before
any application code exists.

**Why this priority**: The layout is the first thing every later feature builds on. Without
it, early contributions set inconsistent precedents that are expensive to undo.

**Independent Test**: From a fresh checkout, a contributor who has not seen the layout is given
a list of example work items (one per area below) and finds the correct folder for each using
only the folders and their READMEs.

**Acceptance Scenarios**:

1. **Given** a fresh checkout, **When** a contributor opens any building-block folder, **Then**
   they can tell its deployable apps, shared libraries, tests, and, where present,
   infrastructure or container definitions apart by folder alone.
2. **Given** a task touching the Management Web UI, the REST API, persistence and migrations, object
   storage integration, or local orchestration, **When** a contributor opens `src/platform`,
   **Then** exactly one folder is documented as the owner of each of those areas, and the
   documentation directs contract changes to `src/shared`.
3. **Given** a task in the coach's workspace, **When** a contributor opens `src/client`,
   **Then** they find distinct homes for the desktop application, its shared UI and domain
   libraries, and the block's `tests` folder.

---

### User Story 2 - Add a New Analytics Container Repeatably (Priority: P2)

As a Staff contributor, I want a documented, repeatable pattern for adding an analytics
container, so every container is structured the same way and the Staff Manager stays separate
from the containers it supervises.

**Why this priority**: The distributed analytics system is expected to grow beyond Detector and
Render; a consistent per-container shape keeps that growth reviewable.

**Independent Test**: Following only the Staff documentation, a contributor describes the
folders and files a new container named "Example" would need, and the result matches the shape
of Detector and Render.

**Acceptance Scenarios**:

1. **Given** `src/staff`, **When** a contributor inspects it, **Then** the Staff Manager, the
   Staff SDK, and the container definitions are in separate folders, and no container lives
   inside the manager's folder or vice versa.
2. **Given** the Detector and Render container folders, **When** a contributor compares them,
   **Then** both follow the same documented per-container structure, and their tests live in
   the Staff block's `tests` folder.
3. **Given** the Staff documentation, **When** a contributor wants to add a container, **Then**
   it lists the steps and the required per-container structure.

---

### User Story 3 - Keep Building Blocks Decoupled (Priority: P3)

As a maintainer, I want contracts shared between building blocks to have one documented home,
so blocks depend on published contracts rather than each other's internals.

**Why this priority**: The Component Boundaries principle requires the Client and Staff to reach
the Platform only through its interfaces; the layout should make the right dependency the
obvious one.

**Independent Test**: A maintainer reviews the layout documentation and confirms it names
`src/shared` as the single home for cross-block contracts, states which block owns each
contract and which blocks may consume it, and states that blocks must not depend on another
block's internal folders.

**Acceptance Scenarios**:

1. **Given** the Client or Staff needs a Platform interface definition, **When** a contributor
   reads the layout documentation, **Then** it directs them to that contract in `src/shared`,
   which identifies the Platform as its owner.
2. **Given** the layout documentation, **When** a maintainer reviews the dependency rules,
   **Then** it states that a block may depend on `src/shared` but never on another block's
   internal folders, and that `src/shared` depends on no building block.

---

### User Story 4 - Orient From the Repository Root (Priority: P3)

As a newcomer, I want the root README to lead me to an overview of the whole `src` layout, so I
understand the monorepo before opening individual folders.

**Why this priority**: Discoverability matters, but the per-folder READMEs already deliver most
of the value.

**Independent Test**: Starting from the root README, a newcomer reaches the `src` overview in
one link and, from it, every building block's README.

**Acceptance Scenarios**:

1. **Given** the root README, **When** a newcomer follows its source-layout link, **Then** they
   reach an overview describing all three building blocks, the shared contracts folder, and
   their internal areas.
2. **Given** any folder defined by this layout, **When** a contributor opens it, **Then** it
   contains a short README stating the folder's purpose and what belongs there.

### Edge Cases

- Folders defined by the layout must stay visible in a fresh checkout even when they contain
  no application code yet; the README in each folder satisfies this.
- Work that seems to span blocks (for example, a Platform API change consumed by the Client)
  must be placed with the owning block's contract, not duplicated in each consumer.
- PostgreSQL, the S3-compatible object store, and the container runtime are external
  dependencies, not source components. The Platform owns their configuration and integration
  code but they do not become their own source folders as separate products.
- Code that only one block uses must stay inside that block, even if it looks reusable. UI
  components and domain logic must stay inside their block even when the Client and the
  Management Web UI need similar code; only contracts may move to `src/shared`.
- A future analytics container that does not fit the per-container pattern must be raised as
  an architecture change rather than placed ad hoc.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: `src` MUST contain exactly four immediate folders: the three building blocks
  `client`, `platform`, and `staff`, and `shared` for cross-block contracts, plus a `src`
  overview README.
- **FR-002**: Within each building block, deployable applications, shared libraries, tests, and,
  where the block has them, infrastructure or container definitions MUST live in distinct,
  consistently named folders
  that follow the conventions of that block's technology.
- **FR-003**: `src/platform` MUST provide exactly one documented owning folder for each of:
  the Management Web UI, the REST API, persistence and schema migrations, object storage
  integration, and local development orchestration. The contracts the Platform publishes to
  other blocks MUST live in `src/shared`, not `src/platform`.
- **FR-004**: The layout documentation MUST state that the Management Web UI is served by the
  Platform in production and is not deployed as a separate service.
- **FR-004a**: The Platform's local development orchestration MUST cover only Platform
  resources (Management Web UI, REST API, database, and object storage) and MUST NOT reference
  Staff or Client folders. The Staff documentation MUST state that Staff runs independently
  during local development and reaches the Platform only through its published interfaces.
- **FR-005**: `src/client` MUST provide distinct homes for the coach's desktop application and
  its shared UI and domain libraries; its tests follow FR-009.
- **FR-006**: `src/staff` MUST keep the Staff Manager, the Staff SDK, and the analytics
  container definitions in separate folders. Detector and Render MUST each have their own
  container folder.
- **FR-007**: Every analytics container folder MUST follow one documented per-container
  structure, and the Staff documentation MUST describe the steps to add a new container using
  that structure.
- **FR-008**: Contracts consumed across building blocks MUST live in `src/shared`, and each
  contract MUST identify the building block that owns it. `src/shared` MUST hold contracts
  only: no UI components, domain logic, utilities, or other block implementation code. It
  MUST NOT depend on any building block. The
  documentation MUST state that blocks may depend on `src/shared` but never on another
  block's internal folders.
- **FR-009**: Each building block MUST have exactly one `tests` folder, separate from its apps
  and libraries, containing distinct `unit`, `integration`, and `contract` areas as required by
  the Testing Standards principle. Tests MUST NOT be placed inside app or library folders,
  except in JavaScript/TypeScript projects whose test toolchain expects co-located tests
  (for example Vitest component tests and Playwright suites); those tests stay in the project
  folder, and the block's `tests` README MUST point to them.
- **FR-010**: Every folder defined by this layout MUST contain a short README describing its
  purpose and what belongs in it.
- **FR-011**: The root README MUST link to the `src` overview, and the overview MUST link to
  each building block's README.
- **FR-012**: The change MUST be limited to folders, placeholder files, and documentation. It
  MUST NOT add application code, runnable projects, dependencies, build pipelines, runtime
  contracts, deployment changes, or support claims.

### Key Entities

- **Building Block**: One of `client`, `platform`, or `staff`; owns its folders and publishes
  contracts that other blocks may consume.
- **Area**: A folder within a building block with one responsibility (app, library, tests,
  infrastructure, container, or contracts).
- **Shared Area**: The `src/shared` folder; holds only cross-block contracts and depends on
  no building block.
- **Published Contract**: An interface definition a building block exposes to other blocks,
  kept in `src/shared` and labelled with its owning block; the only permitted cross-block
  dependency.
- **Analytics Container**: A Staff container definition following the shared per-container
  structure; Detector and Render are the first two.
- **Layout README**: The short description in each folder stating its purpose and contents.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In a fresh checkout, `src` contains exactly the three building-block folders and
  `shared`, and 100% of folders defined by the layout contain a README.
- **SC-002**: Given one example work item for each of the five Platform areas and for each
  Client and Staff area, a contributor unfamiliar with the layout places at least 90% correctly
  within 10 minutes, using only the folders and READMEs.
- **SC-003**: Using only the Staff documentation, a contributor can describe the complete
  structure for a new analytics container in under 5 minutes, and it matches Detector and
  Render with no differences.
- **SC-004**: From the root README, every building block's README is reachable in at most two
  links.
- **SC-005**: Review of all changed files finds zero application code, runnable projects,
  dependencies, pipelines, runtime contract changes, deployment changes, or support claims.

## Assumptions

- The Herberger Constitution and the
  [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) define component
  boundaries; this layout reflects them and does not change any component's responsibility.
- Placing contracts in `src/shared` does not change ownership: the Platform remains the
  authority for its interfaces and owns its contracts there. The Staff SDK remains in
  `src/staff` as the Staff-side consumer of those contracts.
- "Every folder has a README" applies to every folder this layout defines, not to folders that
  future tooling or code generation creates.
- Exact folder names within each block are a planning decision, provided they follow the
  block's technology conventions and meet the requirements above.
- "Admin web UI" in the input refers to the Management Web UI.
- Technologies named in the input (.NET Aspire, React, Electron, containers) describe the
  existing architecture; this feature does not select or qualify any additional technology.
