# Feature Specification: Organize Source Folders

> **Superseded by [Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md).**

**Feature Branch**: `main` (no feature branch created)

**Created**: 2026-12-16

**Status**: Ready

**Input**: User description: "create a folder structure underneath the src/ folder with a folder per building block of the solution"

## Dependencies

None

## Clarifications

### Session 2026-12-16

- Q: How should staff source folders be grouped under `src`? → A: Use `src/staff` with `manager`, `sdk`, and `containers` directly beneath it. Keep Detector and Render within `containers`.
- Q: Where should reviewers retrieve the Fundamental Architecture needed for User Story 2? → A: Add the canonical document under `docs/` and cite it (recommended)
- Q: Where does the Management Web UI belong in the source layout? → A: It belongs under `src/platform`. Do not create a dedicated Management Web UI folder in this scaffold.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Find the Right Component Folder (Priority: P1)

As a contributor, I want the source folders to match Herberger's architecture so I can tell where new work belongs before any application code exists.

**Why this priority**: A shared layout makes component ownership visible from the first contribution.

**Independent Test**: From a fresh checkout, verify that `src` contains only `client`, `platform`, and `staff`, then locate the Staff Manager, shared Staff SDK, Detector, and Render within `src/staff`.

**Acceptance Scenarios**:

1. **Given** a fresh checkout, **When** a contributor lists the directories immediately under `src`, **Then** they find exactly `client`, `platform`, and `staff`, with no top-level `management-web-ui` folder.
2. **Given** work on staff supervision, shared staff communication, object detection, or overlay rendering, **When** a contributor inspects `src/staff`, **Then** they find `manager`, `sdk`, and `containers` directly beneath it, with separate Detector and Render folders inside `containers`.

---

### User Story 2 - Review the Layout Without Implying Runtime Changes (Priority: P2)

As a maintainer, I want to verify that the new folders preserve the agreed architecture and do not imply that anything has been implemented or qualified.

**Why this priority**: The repository must make clear that the Management Web UI belongs under Platform source and remains served by the Platform in production.

**Independent Test**: Review the proposed change against the constitution and the [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md). Confirm that the source layout is the only change to the product and that the ownership guidance preserves the existing production boundaries.

**Acceptance Scenarios**:

1. **Given** the Platform source folder, **When** a maintainer reads the ownership guidance, **Then** it identifies `src/platform` as the home for future Management Web UI source, states that the scaffold does not create a dedicated UI folder, and explains that the Platform serves the UI in production rather than deploying it as a separate service.
2. **Given** the layout-only change, **When** a maintainer reviews the changed files, **Then** they find no new runnable projects, runtime contracts, access controls, initialization behavior, deployment changes, or platform support claims.

### Edge Cases

- Required source folders must be visible in a fresh checkout even before application code exists. The Management Web UI is represented in the ownership mapping under `src/platform`, not by a dedicated scaffold folder.
- PostgreSQL, RustFS, the external mail relay, and the container runtime appear in the architecture but are not Herberger source components. Embedded capabilities and one-shot initialization do not become top-level components either.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: `src` MUST contain exactly three immediate directories: `client`, `platform`, and `staff`. The Management Web UI MUST be assigned to `src/platform`; this scaffold MUST NOT create a dedicated Management Web UI folder.
- **FR-002**: `src/staff` MUST contain exactly three immediate directories: `manager` for the Staff Manager, `sdk` for the Staff SDK shared by both workers, and `containers` for Staff Containers. `src/staff/containers` MUST contain distinct immediate directories for Detector and Render.
- **FR-003**: All required source locations MUST be present in a fresh checkout before application code is added.
- **FR-004**: The repository MUST document the component-to-folder mapping and each component's responsibility. The mapping MUST distinguish Staff Manager supervision from worker processing and state that the Management Web UI belongs under `src/platform` and is served by the Platform in production.
- **FR-005**: The change MUST be limited to establishing and documenting source ownership. It MUST NOT scaffold runnable projects, add dependencies, alter runtime contracts or deployment topology, change access controls or initialization, or claim implementation or qualified support.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A fresh checkout contains exactly three top-level source folders (`client`, `platform`, and `staff`), and the documented mapping accounts for all five constitutional components without a dedicated Management Web UI scaffold folder.
- **SC-002**: Using the documented mapping, a reviewer can locate all four staff building blocks (Staff Manager, Staff SDK, Detector, and Render) in the required hierarchy and identify both the Management Web UI's source location and which component serves it in production.
- **SC-003**: Review of all changed files finds zero changes to runtime contracts, access controls, initialization behavior, deployment topology, or support claims.

## Assumptions

- The Herberger Constitution and the repository's [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) define the component boundaries. Grouping the Management Web UI under Platform source preserves its separate club-administration responsibility. Grouping staff source under a common parent does not change Staff Manager or Staff Containers responsibilities, or the workers' use of the shared Staff SDK.
- This feature establishes ownership only. Folder names not prescribed above and how to keep empty locations visible are planning decisions, provided the mapping is clear and the checkout criteria are met.
