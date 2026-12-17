# Tasks: Organize Source Folders

**Input**: Design documents from `specs/20261216-221706-organize-source-folders/`

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, and `quickstart.md`. No contracts or runtime interfaces are required.

**Tests**: No new automated test files are required. Run the independent validation steps documented in `quickstart.md` for each story.

## Phase 1: Setup

**Purpose**: Project initialization and shared infrastructure.

No setup tasks are needed; this feature adds no dependencies or application projects.

## Phase 2: Foundational

**Purpose**: Blocking prerequisites for user stories.

No foundational tasks are needed; the stories operate on repository folders and documentation only.

---

## Phase 3: User Story 1 - Find the Right Component Folder (Priority: P1) - MVP

**Goal**: Establish the exact source hierarchy with tracked placeholders and document ownership for the five components and four staff building blocks.

**Independent Test**: Run the directory assertions in `specs/20261216-221706-organize-source-folders/quickstart.md` from the repository root; confirm `src` has exactly `client`, `platform`, and `staff`, `src/staff` has exactly `manager`, `sdk`, and `containers`, and `src/staff/containers` has exactly `detector` and `render`. Review `docs/source-layout.md` against the stated ownership mapping.

- [ ] T001 [P] [US1] Add `.gitkeep` placeholders at `src/client/.gitkeep`, `src/platform/.gitkeep`, `src/staff/.gitkeep`, `src/staff/manager/.gitkeep`, `src/staff/sdk/.gitkeep`, `src/staff/containers/.gitkeep`, `src/staff/containers/detector/.gitkeep`, and `src/staff/containers/render/.gitkeep` so every required empty directory persists in a fresh checkout.
- [ ] T002 [P] [US1] Create `docs/source-layout.md` documenting Client, Platform, Management Web UI, Staff Manager, Staff SDK, Detector, and Render responsibilities; distinguish Manager supervision from worker processing; state that Management Web UI source belongs under `src/platform` and is served by Platform in production; clarify this scaffold adds no implementation or separate UI service.
- [ ] T003 [US1] Run the exact, case-sensitive source directory assertions from `specs/20261216-221706-organize-source-folders/quickstart.md` and confirm there is no dedicated Management Web UI directory under `src`.

**Checkpoint**: The required source locations exist in a fresh checkout and the ownership guide maps each component without implying runtime implementation.

---

## Phase 4: User Story 2 - Review the Layout Without Implying Runtime Changes (Priority: P2)

**Goal**: Make the canonical architecture reference available with its diagram and verify the proposed change preserves component and production boundaries without adding runtime behavior.

**Independent Test**: On the proposed tracked change or a committed checkout, use the reference-bundle checks in `specs/20261216-221706-organize-source-folders/quickstart.md` to verify both architecture files are tracked and the Markdown image target resolves. Review the changed-file list and ownership guide against the constitution and architecture document; find no runnable projects, runtime contracts, access-control or initialization changes, deployment changes, or support claims.

- [ ] T004 [P] [US2] Include `docs/Herberger-Fundamental-Architecture.md` unchanged in the tracked feature change, preserving its canonical content and its relative diagram link.
- [ ] T005 [P] [US2] Include `docs/Herberger-Fundamental-Architecture.svg` unchanged in the tracked feature change as the sibling diagram referenced by `docs/Herberger-Fundamental-Architecture.md`.
- [ ] T006 [US2] Review `docs/source-layout.md` and the complete changed-file list against `.specify/memory/constitution.md` and `docs/Herberger-Fundamental-Architecture.md`; confirm Platform serves the Management Web UI in production and the change adds no runnable projects, dependencies, interfaces, deployment or access-control changes, initialization behavior, or support claims.
- [ ] T007 [US2] Run the reference-bundle and scope checks in `specs/20261216-221706-organize-source-folders/quickstart.md` against the proposed tracked change; verify both architecture paths are tracked, the SVG target exists, and the final change list contains only the planned placeholders and documentation.

**Checkpoint**: Reviewers can access the architecture document and diagram, and the final change remains limited to source ownership and documentation.

---

## Phase 5: Polish & Cross-Cutting Concerns

**Purpose**: Cross-story work beyond the scope and validations already included above.

No additional polish tasks are needed; the architecture-boundary and final-scope checks are included in User Story 2.

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No tasks; no dependencies.
- **Foundational (Phase 2)**: No tasks; no shared prerequisites block the stories.
- **User Story 1 (Phase 3)**: Can start immediately. T003 depends on T001 and T002.
- **User Story 2 (Phase 4)**: T004 and T005 can run independently of User Story 1 and each other. T006 and T007 require the User Story 1 layout and ownership guide; T006 also follows T004/T005, and T007 follows T006 to validate the complete tracked change.
- **Polish (Phase 5)**: No separate tasks; cross-cutting scope review is included in User Story 2.

### User Story Dependencies

- **User Story 1 (P1)**: No prerequisites; delivers the MVP source tree and ownership guide.
- **User Story 2 (P2)**: Reference-file inclusion can proceed independently, but final review and scope validation depend on User Story 1's files.

### Parallel Opportunities

- T001 and T002 touch separate paths and can run in parallel.
- T004 and T005 preserve separate canonical reference files and can run in parallel; both can also proceed while User Story 1 is underway.
- Validation tasks follow their required implementation inputs and are not parallelizable with those inputs.

## Parallel Example: User Story 1

```text
Task T001: Add the eight source-tree .gitkeep placeholders.
Task T002: Create docs/source-layout.md with the ownership mapping.
```

## Parallel Example: User Story 2

```text
Task T004: Include docs/Herberger-Fundamental-Architecture.md unchanged.
Task T005: Include docs/Herberger-Fundamental-Architecture.svg unchanged.
```

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete T001 and T002 (in parallel where practical).
2. Complete T003 and verify the exact directory hierarchy and ownership mapping.
3. Stop at the User Story 1 checkpoint; the source layout is the MVP.

### Incremental Delivery

1. Deliver User Story 1 as the independently checked layout-and-ownership MVP.
2. Add the canonical reference bundle for User Story 2.
3. Complete T006 and T007 to verify architecture boundaries, tracked references, and the final change scope.

### Parallel Team Strategy

One contributor can create placeholders and another can write the ownership guide; a third can preserve the canonical architecture reference files. Complete the story validations after these independent file changes are ready.
