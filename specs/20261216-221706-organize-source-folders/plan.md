# Implementation Plan: Organize Source Folders

**Branch**: `main` | **Date**: 2026-12-16 | **Spec**: `specs/20261216-221706-organize-source-folders/spec.md`

**Input**: Feature specification from `specs/20261216-221706-organize-source-folders/spec.md`

## Summary

Establish exactly three source ownership areas: `src/client`, `src/platform`, and `src/staff`. Under `src/staff`, create `manager`, `sdk`, and `containers`, with separate `detector` and `render` folders under `containers`. Use tracked placeholders to preserve empty locations and add `docs/source-layout.md` to document component responsibilities. The Management Web UI belongs under `src/platform` and is served by the Platform in production; do not create a dedicated UI folder or service. Include the canonical architecture document and its linked SVG in the tracked change. This is a layout-and-documentation change only and introduces no runtime behavior.

## Technical Context

**Language/Version**: N/A; no application code is introduced

**Primary Dependencies**: None

**Storage**: N/A

**Testing**: Run the PowerShell directory assertions in [quickstart.md](quickstart.md) from a fresh checkout. They enumerate immediate directories with `Get-ChildItem -Force` and use ordinal, case-sensitive equality and exact counts. Verify the canonical architecture Markdown document and its relative SVG target resolve and both files are in the tracked change. Review the ownership guide and changed-file scope against the constitution and [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md).

**Target Platform**: Repository checkout on supported contributor platforms; no runtime target change

**Project Type**: Multi-component product repository; this feature only establishes source layout

**Performance Goals**: N/A

**Constraints**: Exactly three immediate directories under `src`: `client`, `platform`, and `staff`; exactly three immediate directories under `src/staff`: `manager`, `sdk`, and `containers`; and distinct `detector` and `render` directories under `src/staff/containers`. Empty required locations must be represented by tracked placeholder files. Management Web UI source belongs to `src/platform` and is served by Platform in production. Include the canonical architecture document and its linked SVG in the tracked change. Do not add executable projects, dependencies, interfaces, deployment or access-control changes, initialization behavior, or support claims.

**Scale/Scope**: Three source roots, four staff building blocks, an ownership guide, and the canonical architecture document with its diagram; no application code

## Constitution Check

*Gate before Phase 0: PASS.*

| Principle | Assessment |
|---|---|
| I. Component Boundaries | PASS - the hierarchy reflects the five fixed components; Manager supervision and worker processing remain distinct, and the Management Web UI belongs to Platform. |
| II. Platform-Enforced Access | PASS - no interfaces, credentials, data access, or access controls change. |
| III. Explicit Persistence and Deployment | PASS - no persistence, initialization, runtime, or deployment topology changes; Platform continues to serve the Management Web UI. |
| IV. Qualified Support Claims | PASS - no implementation or platform-support claims are added. |
| V. Reviewable Compliance | PASS - the plan maps component ownership, identifies reference artifacts required in the tracked change, and specifies scope and verification. |

No exceptions or complexity justification are required.

## Project Structure

### Documentation (this feature)

```text
specs/20261216-221706-organize-source-folders/
|-- plan.md
|-- research.md
|-- data-model.md
|-- quickstart.md
`-- tasks.md              # Phase 2 output (/speckit-tasks command)
```

No `contracts/` directory is required: this feature introduces no external or runtime interface.

### Source Code (repository root)

```text
src/
|-- client/
|   `-- .gitkeep
|-- platform/
|   `-- .gitkeep
`-- staff/
    |-- .gitkeep
    |-- manager/
    |   `-- .gitkeep
    |-- sdk/
    |   `-- .gitkeep
    `-- containers/
        |-- detector/
        |   `-- .gitkeep
        `-- render/
            `-- .gitkeep

docs/
|-- Herberger-Fundamental-Architecture.md
|-- Herberger-Fundamental-Architecture.svg
`-- source-layout.md
```

**Structure Decision**: Use one lower-case, descriptive directory for each required top-level source area. Group Staff Manager, shared Staff SDK, and Staff Containers under `src/staff`; keep Detector and Render as separate container children. `.gitkeep` files make empty required directories persist in a fresh checkout. Document ownership in `docs/source-layout.md`, outside `src`, so `src` contains exactly the three specified immediate directories. The Management Web UI is mapped to `src/platform`, not represented by a separate scaffold folder. Include the canonical architecture Markdown and its linked SVG unchanged in the tracked change, and verify both are delivered to reviewers rather than relying on local working-tree copies.

## Constitution Check (post-design)

*Gate after Phase 1: PASS.* The proposed tree preserves component ownership, leaves access and production boundaries unchanged, and makes no implementation or qualification claims. The ownership guide will state that Platform serves the Management Web UI in production and that it is not a separate production service. The canonical architecture document and linked SVG are explicit tracked deliverables. Validation uses ordinal, case-sensitive directory-name comparisons over `-Force` listings and checks that no prohibited runtime artifacts are introduced.

## Complexity Tracking

No constitution violations; no additional projects, interfaces, or abstractions are proposed.
