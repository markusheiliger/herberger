---
description: "Task list for Source Layout by Building Block"
---

# Tasks: Source Layout by Building Block

**Input**: Design documents from `specs/20261221-190308-src-building-blocks/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/layout.md](contracts/layout.md),
[quickstart.md](quickstart.md)

**Tests**: The spec requests no automated tests. Validation uses the
[quickstart](quickstart.md) checks in the final phase.

**Organization**: Tasks are grouped by user story. Every task creates or edits only Markdown
files. Each README follows the "README content contract" in
[contracts/layout.md](contracts/layout.md) and the rules for `Layout README.purpose`,
`Layout README.what belongs here`, `Layout README.what does not` and
`Layout README.links` in [data-model.md](data-model.md). Each README MUST NOT claim that
anything is implemented, supported or qualified (Principle IV).

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (US1–US4)

---

## Phase 1: Setup

**Purpose**: Confirm the starting state before creating the layout.

- [X] T001 Confirm that `src/` contains only `src/.gitkeep` and that none of the 38 folders in [contracts/layout.md](contracts/layout.md) exist yet; stop and report any conflicting content in `src/`

---

## Phase 2: Foundational

**Purpose**: Create the overview every README links back to.

**⚠️ CRITICAL**: All user-story READMEs link to this file as their parent or ancestor.

- [X] T002 Create `src/README.md` with a one-paragraph purpose, the full layout tree copied from [contracts/layout.md](contracts/layout.md), a link to the root `README.md`, and empty "Building blocks" and "Dependency rules" headings for US3 and US4 to fill (data-model.md `Layout README.purpose`, `Layout README.links`)

**Checkpoint**: The layout overview exists.

---

## Phase 3: User Story 1 - Know Where New Work Belongs (Priority: P1) 🎯 MVP

**Goal**: The Platform and Client blocks show where apps, libraries, tests and infrastructure
belong.

**Independent Test**: Using only the folders and READMEs under `src/platform` and
`src/client`, a contributor places one example task per area into the correct folder
(spec User Story 1; SC-002).

### Platform

- [X] T003 [P] [US1] Create `src/platform/README.md`: purpose of the Platform block; the area-to-folder table from research R2; a statement that the Management Web UI is served by the Platform in production and is not a separate service (FR-004); links to `src/README.md` and to `src/`, `deploy/` and `tests/` (data-model.md `Building Block.name`, `Building Block.path`, `Area.kind`)
- [X] T004 [P] [US1] Create `src/platform/src/README.md` listing the six project folders, their areas, and that Platform contracts for other blocks live in `src/shared/platform-api`, not here (FR-003)
- [X] T005 [P] [US1] Create `src/platform/src/Herberger.Platform.AppHost/README.md`: local development orchestration of Platform resources only (Management Web UI, REST API, database, object storage); it MUST NOT reference Staff or Client folders (FR-004a; data-model.md `Area.kind` = `orchestration`)
- [X] T006 [P] [US1] Create `src/platform/src/Herberger.Platform.ServiceDefaults/README.md`: shared Aspire service defaults library used by Platform services; no orchestration code (research R2; data-model.md `Area.kind` = `library`)
- [X] T007 [P] [US1] Create `src/platform/src/Herberger.Platform.Api/README.md`: REST API app that also serves the Management Web UI in production (FR-004; data-model.md `Area.kind` = `app`)
- [X] T008 [P] [US1] Create `src/platform/src/Herberger.Platform.ManagementUi/README.md`: the Management Web UI single-page app source, built for and served by the Api project; no separate deployment (FR-004)
- [X] T009 [P] [US1] Create `src/platform/src/Herberger.Platform.Persistence/README.md`: PostgreSQL access using Dapper with CQRS-style commands and queries, and FluentMigrator schema migrations (Principle III; data-model.md `Area.kind` = `library`)
- [X] T010 [P] [US1] Create `src/platform/src/Herberger.Platform.Storage/README.md`: object storage integration through the S3 API, with RustFS as the default store (Principle III; data-model.md `Area.kind` = `library`)
- [X] T011 [P] [US1] Create `src/platform/deploy/README.md`: future home of the Docker Compose stamp definitions; contains no deployment definitions yet (research R3; FR-012; data-model.md `Area.kind` = `infrastructure`)
- [X] T012 [P] [US1] Create `src/platform/tests/README.md`, `src/platform/tests/unit/README.md`, `src/platform/tests/integration/README.md` and `src/platform/tests/contract/README.md` describing what each test kind covers for the Platform under Principle VII (data-model.md `Tests Folder.path`, `Tests Folder.sub-areas`)

### Client

- [X] T013 [P] [US1] Create `src/client/README.md`: purpose of the coach's workspace block; the `apps`, `packages` and `tests` folders; Electron packaging configuration belongs to `apps/desktop` and there is no separate infrastructure folder (research R5); links to `src/README.md` and children (data-model.md `Building Block.name`, `Building Block.path`)
- [X] T014 [P] [US1] Create `src/client/apps/README.md` and `src/client/apps/desktop/README.md` describing the deployable Electron app (data-model.md `Area.kind` = `app`)
- [X] T015 [P] [US1] Create `src/client/packages/README.md`, `src/client/packages/ui/README.md` and `src/client/packages/domain/README.md`: Client-only UI components and domain logic, which MUST stay in the Client and never move to `src/shared` (FR-008; data-model.md `Area.kind` = `library`)
- [X] T016 [P] [US1] Create `src/client/tests/README.md`, `src/client/tests/unit/README.md`, `src/client/tests/integration/README.md` and `src/client/tests/contract/README.md` describing what each test kind covers for the Client (data-model.md `Tests Folder.path`, `Tests Folder.sub-areas`)

**Checkpoint**: Platform and Client areas are fully documented and placeable.

---

## Phase 4: User Story 2 - Add a New Analytics Container Repeatably (Priority: P2)

**Goal**: Staff separates the Manager, SDK and containers, and documents a repeatable
per-container pattern.

**Independent Test**: Using only `src/staff/containers/README.md`, a contributor describes the
full structure for a new container named `example` that matches `detector` and `render`
(spec User Story 2; SC-003).

- [X] T017 [US2] Create `src/staff/README.md`: purpose of the distributed analytics block; the `manager`, `sdk`, `containers` and `tests` folders; Staff runs independently in local development and reaches the Platform only through `src/shared/platform-api` (FR-004a); links to `src/README.md` and children (data-model.md `Building Block.name`, `Building Block.path`)
- [X] T018 [P] [US2] Create `src/staff/manager/README.md`, `src/staff/manager/Herberger.Staff.Manager/README.md` (Manager app with tray and headless modes) and `src/staff/manager/Herberger.Staff.Manager.Core/README.md` (shared core library); the Manager supervises containers and performs no video processing (research R6; Principle I; data-model.md `Area.kind`)
- [X] T019 [P] [US2] Create `src/staff/sdk/README.md`: the Python Staff SDK used by containers to reach the Platform; it is Staff code and does not belong in `src/shared` (research R7; data-model.md `Area.kind` = `sdk`)
- [X] T020 [US2] Create `src/staff/containers/README.md`: one folder per analytics container, named per data-model.md `Analytics Container.name` at the path in `Analytics Container.path`; the per-container structure (README now; later the container definition, Python project and source); tests under `src/staff/tests/<kind>/<name>/`; numbered steps to add a container; containers that do not fit the pattern are raised as architecture changes (FR-007; research R8)
- [X] T021 [P] [US2] Create `src/staff/containers/detector/README.md` following the per-container structure from T020 (depends on T020)
- [X] T022 [P] [US2] Create `src/staff/containers/render/README.md` following the per-container structure from T020 (depends on T020)
- [X] T023 [P] [US2] Create `src/staff/tests/README.md`, `src/staff/tests/unit/README.md`, `src/staff/tests/integration/README.md` and `src/staff/tests/contract/README.md`, including that container tests go in a `<name>` subfolder of each kind (data-model.md `Tests Folder.path`, `Tests Folder.sub-areas`, `Analytics Container.name`)

**Checkpoint**: Staff structure and the container pattern are documented.

---

## Phase 5: User Story 3 - Keep Building Blocks Decoupled (Priority: P3)

**Goal**: Cross-block contracts have one documented home and dependency rules are explicit.

**Independent Test**: A maintainer confirms the documentation names `src/shared` as the only
home for cross-block contracts, identifies the owner and consumers of each, and states the
dependency rules (spec User Story 3).

- [X] T024 [P] [US3] Create `src/shared/README.md`: contracts only, with no UI components, domain logic, utilities or other implementation code; depends on no building block; one folder per contract named per data-model.md `Published Contract.folder name` under `Shared Area.path` (FR-008; research R9)
- [X] T025 [P] [US3] Create `src/shared/platform-api/README.md` naming the Platform as owner and the Client, Staff Manager and Staff SDK as consumers (data-model.md `Published Contract.owning block`, `Published Contract.consuming blocks`)
- [X] T026 [US3] Fill the "Dependency rules" section of `src/README.md`: blocks may depend on `src/shared`, never on another block's folders; `src/shared` depends on nothing; the Platform's orchestration covers only Platform resources (FR-004a, FR-008; data-model.md `Building Block` rules)

**Checkpoint**: Boundaries are documented end to end.

---

## Phase 6: User Story 4 - Orient From the Repository Root (Priority: P3)

**Goal**: The root README leads to the `src` overview, which links to every block.

**Independent Test**: From the root `README.md`, a newcomer reaches every block README in at
most two links (spec User Story 4; SC-004).

- [X] T027 [US4] Fill the "Building blocks" section of `src/README.md` with one line per top-level folder (`shared`, `platform`, `client`, `staff`) linking to its README (FR-011; depends on T026 because both edit `src/README.md`)
- [X] T028 [P] [US4] Update the root `README.md`: link the `src/` entry to `src/README.md` and describe it as the monorepo's building blocks; reword the `tests/` entry to say block tests live in each block's `tests` folder and the root folder is reserved for future cross-block end-to-end tests (FR-011; research R11)

**Checkpoint**: Navigation from the root works.

---

## Phase 7: Polish & Cross-Cutting Concerns

- [X] T029 Remove `src/.gitkeep`, now redundant because `src/README.md` keeps the folder in version control (research R11)
- [X] T030 [P] Add a "Superseded by [Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md)" note below the title of `specs/20261216-221706-organize-source-folders/spec.md`; change nothing else (research R12)
- [X] T031 Review every `src/**/README.md` against the README content contract in [contracts/layout.md](contracts/layout.md), canonical terms (Principle VIII) and the no-claims rule (Principle IV); fix any gaps in the affected README
- [X] T032 Run quickstart checks 1–5 from [quickstart.md](quickstart.md) and fix any reported differences, missing READMEs, extra files or broken links (step 5 is the manual SC-002 and SC-003 usability check; if no contributor unfamiliar with the layout is available, record it as pending rather than passed)
  - Result 2026-12-21: checks 1–4 passed. Step 5 (SC-002, SC-003) is pending: it needs a contributor unfamiliar with the layout.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)** → **Foundational (Phase 2)** → user stories → **Polish (Phase 7)**.
- **Foundational** blocks all user stories because every README links up to `src/README.md`.

### User Story Dependencies

- **US1 (P1)**, **US2 (P2)**, **US3 (P3)**: independent after Phase 2.
- **US4 (P3)**: T027 follows T026 (same file). T028 is independent.
- US2's link from `src/staff/README.md` to `src/shared/platform-api` resolves once US3 is
  done; quickstart check 3 runs in Phase 7 after both.

### Within Each User Story

- US2: T020 defines the container pattern before T021 and T022.
- All other tasks in a story touch different files and can run in parallel.

### Parallel Opportunities

- T003–T016 (US1): all 14 in parallel.
- T018, T019, T023 (US2) in parallel with T017; T021 and T022 in parallel after T020.
- T024 and T025 (US3) in parallel.
- US1, US2 and US3 can run in parallel after Phase 2.

---

## Parallel Example: User Story 1

```text
Task: "Create src/platform/README.md ..." (T003)
Task: "Create src/platform/src/Herberger.Platform.AppHost/README.md ..." (T005)
Task: "Create src/client/README.md ..." (T013)
Task: "Create src/client/packages/README.md, ui/README.md and domain/README.md ..." (T015)
```

## Parallel Example: User Story 2

```text
Task: "Create src/staff/manager/... READMEs" (T018)
Task: "Create src/staff/sdk/README.md" (T019)
Task: "Create src/staff/tests/... READMEs" (T023)
# then, after T020:
Task: "Create src/staff/containers/detector/README.md" (T021)
Task: "Create src/staff/containers/render/README.md" (T022)
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 and Phase 2.
2. Complete Phase 3 (US1).
3. **Stop and validate**: place example tasks using `src/platform` and `src/client` only.

### Incremental Delivery

1. Setup + Foundational → overview exists.
2. US1 → Platform and Client documented (MVP).
3. US2 → Staff and the container pattern.
4. US3 → Shared contracts and dependency rules.
5. US4 → Root navigation.
6. Polish → cleanup, superseded note, full quickstart validation.

---

## Notes

- Every task creates or edits Markdown only; FR-012 forbids code, projects, dependencies,
  pipelines and deployment content.
- Commit after each phase or logical group.

## Phase 8: Convergence

- [X] T033 Review the root `.gitignore` added during implementation: keep it and record the justification in `research.md` R11 and quickstart check 2, or remove it per FR-012 (unrequested)

## Phase 9: Convergence

- [X] T035 Document each building block's `actions` area: add `actions/`, `actions/prepare/`, `actions/build/` and `actions/test/` for `platform`, `client` and `staff` to the tree in `contracts/layout.md` and `src/README.md`, describe the folder in `src/platform/README.md`, `src/client/README.md` and `src/staff/README.md` as the block's CI composite actions run by `.github/workflows/build-and-test.yml`, and add a short README to each of these folders per the README content contract (FR-002, FR-010, US1/AC1, Constitution Development Workflow) (partial)

## Phase 10: Convergence

- [X] T036 Correct the opening of `src/README.md`, which still says the subfolders hold only READMEs and no application code exists: say instead that the tree shows the folders this layout defines, that blocks add their own projects inside them (for example the Platform's Domain, Processing and Email projects), and that each block's README lists its full contents, per FR-010 and US4/AC1 (partial)
