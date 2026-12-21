# Implementation Plan: Source Layout by Building Block

**Branch**: `20261221-190308-src-building-blocks` | **Date**: 2026-12-21 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/20261221-190308-src-building-blocks/spec.md`

## Summary

Create the documented folder layout under `src/` for Herberger's three building blocks
(`platform`, `client`, `staff`) and a contracts-only `shared` folder. Each block follows its
technology's conventions: .NET `src`/`tests` with Aspire for the Platform, an
`apps`/`packages` workspace for the Electron Client, and separate Manager, SDK and container
folders for Staff. Every folder holds only a README describing its purpose. No application
code, projects, dependencies, pipelines or deployments are added.

## Technical Context

**Language/Version**: Markdown only. The layout reflects, but does not introduce, C# / .NET
LTS (Platform, Staff Manager), TypeScript with React and Vite (Management Web UI, Client) and
Python (Staff SDK and containers), per the
[Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md).

**Primary Dependencies**: None added (FR-012).

**Storage**: N/A.

**Testing**: The [quickstart](quickstart.md) checks run in PowerShell 7 against the
[layout contract](contracts/layout.md), plus a manual review of README content.

**Target Platform**: Repository layout; independent of the operating system.

**Project Type**: Monorepo source layout (documentation and placeholders only).

**Performance Goals**: N/A (no runtime behavior). Usability targets are SC-002 and SC-003.

**Constraints**: Placeholders and documentation only; no support claims (Principle IV).

**Scale/Scope**: 38 folders, each with a README; root README update; a note on the superseded
spec.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Assessment | Result |
|---|---|---|
| I. Component Boundaries | The layout maps every component to its own folder: Platform (including the Management Web UI, which it serves), Client, Staff Manager and Staff Containers. Blocks may depend only on `src/shared`. | Pass |
| II. Platform-Enforced Access | No access paths change. READMEs state that Client and Staff reach the Platform only through its published API. | Pass |
| III. Explicit Persistence and Deployment | Persistence/migrations, storage and deployment have documented homes; no technology is changed or added. | Pass |
| IV. Qualified Support Claims | READMEs describe intended ownership only and MUST NOT claim implementation or support. | Pass |
| V. Reviewable Compliance | Affected components: all five, layout only. Verified by the quickstart. No architecture change. | Pass |
| VI. Code Quality | No code is added. One responsibility per folder. | Pass |
| VII. Testing Standards | Each block has `tests/unit`, `tests/integration` and `tests/contract`. | Pass |
| VIII. User Experience Consistency | Folder and README names use the constitution's canonical terms (for example, *Management Web UI*). | Pass |
| IX. Performance Requirements | Not applicable: no runtime behavior. | Pass |

**Post-design re-check**: Pass. The design adds `src/shared` as a fourth top-level folder; this
was a clarified requirement, not a deviation, and holds no implementation code.

## Project Structure

### Documentation (this feature)

```text
specs/20261221-190308-src-building-blocks/
├── plan.md              # This file
├── research.md          # Phase 0 decisions
├── data-model.md        # Layout entities and rules
├── quickstart.md        # Validation guide
├── contracts/
│   └── layout.md        # Required folder set and README content
└── tasks.md             # Phase 2 output (/speckit-tasks)
```

### Source Code (repository root)

```text
src/
├── README.md
├── shared/
│   └── platform-api/
├── platform/
│   ├── src/
│   │   ├── Herberger.Platform.AppHost/
│   │   ├── Herberger.Platform.ServiceDefaults/
│   │   ├── Herberger.Platform.Api/
│   │   ├── Herberger.Platform.ManagementUi/
│   │   ├── Herberger.Platform.Persistence/
│   │   └── Herberger.Platform.Storage/
│   ├── deploy/
│   └── tests/{unit,integration,contract}/
├── client/
│   ├── apps/desktop/
│   ├── packages/{ui,domain}/
│   └── tests/{unit,integration,contract}/
└── staff/
    ├── manager/
    │   ├── Herberger.Staff.Manager/
    │   └── Herberger.Staff.Manager.Core/
    ├── sdk/
    ├── containers/{detector,render}/
    └── tests/{unit,integration,contract}/
```

Every folder contains a `README.md`. The [layout contract](contracts/layout.md) is the
authoritative list and defines the required README content.

**Structure Decision**: Each block uses its technology's convention (research R1–R8);
cross-block contracts live in `src/shared/<owner>-<contract>` (R9); each block has its own
three-part `tests` folder (R10). Also in scope: remove `src/.gitkeep`, link the root README to
`src/README.md` and clarify the role of the root `tests/` folder (R11), and add a
"Superseded by" note to the earlier Organize Source Folders spec (R12).

## Complexity Tracking

No constitution violations.
