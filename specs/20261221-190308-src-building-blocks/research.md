# Research: Source Layout by Building Block

All Technical Context unknowns are resolved below. Technology choices come from the
[Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md); this feature only
decides where each one's source will live.

## R1. Platform block shape

- **Decision**: `src/platform` uses the .NET `src/` + `tests/` convention, with one folder per
  future project named `Herberger.Platform.<Area>`, plus a `deploy/` folder for infrastructure.
- **Rationale**: The Platform is a C# / ASP.NET Core solution composed with .NET Aspire. The
  `src`/`tests` split and dotted project names are what .NET tooling and contributors expect,
  and each area maps to exactly one project folder (FR-003).
- **Alternatives considered**: Flat folders directly under `src/platform` (mixes apps, tests and
  deployment, failing FR-002); `apps/` + `libs/` (a JavaScript-monorepo convention that is
  unusual for .NET).

## R2. Platform areas and folder names

| Area (FR-003) | Folder |
|---|---|
| Local development orchestration | `src/Herberger.Platform.AppHost` |
| Shared Aspire service defaults (library) | `src/Herberger.Platform.ServiceDefaults` |
| REST API (also serves the UI in production) | `src/Herberger.Platform.Api` |
| Management Web UI | `src/Herberger.Platform.ManagementUi` |
| Persistence and schema migrations | `src/Herberger.Platform.Persistence` |
| Object storage integration | `src/Herberger.Platform.Storage` |

- **Decision**: As tabled. The admin web UI uses the constitution's canonical name, *Management
  Web UI* (Principle VIII terminology).
- **Rationale**: `AppHost` and `ServiceDefaults` are the standard Aspire pair; keeping
  ServiceDefaults separate stops orchestration code from leaking into runtime services.
  Persistence and migrations stay together because FluentMigrator migrations and Dapper
  commands and queries evolve against the same schema.
- **Alternatives considered**: A separate `Migrations` project (adds a folder without a
  distinct owner today; can be split later); naming the UI `AdminUi` or `Web` (conflicts with
  the constitution's term).

## R3. Platform infrastructure folder

- **Decision**: `src/platform/deploy/` is the future home of the Docker Compose stamp
  definitions. It contains only a README in this feature.
- **Rationale**: FR-002 requires infrastructure to be distinguishable; FR-012 forbids
  deployment changes, so the folder is a documented placeholder.
- **Alternatives considered**: A repository-level `deploy/` (separates infrastructure from
  the block that owns it).

## R4. Client block shape

- **Decision**: `src/client` uses an `apps/` + `packages/` workspace layout: `apps/desktop`
  for the Electron app and `packages/ui` and `packages/domain` for its shared libraries.
- **Rationale**: This is the common convention for Electron + React + TypeScript + Vite
  monorepos and keeps the deployable app distinct from libraries (FR-005).
- **Alternatives considered**: A single app folder with internal `components/` (does not
  separate libraries from the app); .NET-style `src/` (unconventional for TypeScript).

## R5. Client infrastructure

- **Decision**: No separate infrastructure folder. Electron packaging and signing
  configuration will belong to `apps/desktop`, as the client README states.
- **Rationale**: The Client has no server-side infrastructure; packaging configuration is
  owned by the app it packages. FR-002 applies where infrastructure exists.
- **Alternatives considered**: An empty `client/build` folder (a placeholder with no owner).

## R6. Staff Manager

- **Decision**: `src/staff/manager/` contains `Herberger.Staff.Manager` (the deployable app,
  with tray and headless modes) and `Herberger.Staff.Manager.Core` (the shared core library).
- **Rationale**: The architecture specifies a C# shared core with an Avalonia tray UI that
  headless mode does not start. Separating the core library from the app reflects that.
- **Alternatives considered**: Separate tray and headless apps (the architecture describes
  modes of one Manager, not two products).

## R7. Staff SDK

- **Decision**: `src/staff/sdk/` is a single folder for the Python Staff SDK package.
- **Rationale**: The SDK is one `uv`-built wheel; its internal Python layout is an
  implementation decision for the feature that creates it.
- **Alternatives considered**: Moving the SDK to `src/shared` (rejected by clarification: the
  SDK is Staff implementation code, and `src/shared` is contracts only).

## R8. Analytics container pattern

- **Decision**: Each container lives in `src/staff/containers/<name>/`, named in lowercase
  kebab-case (`detector`, `render`). The `containers/README.md` defines the per-container
  structure and the steps to add one. Each container will later hold its container
  definition, its Python project and its source; its tests go in
  `src/staff/tests/<kind>/<name>/`.
- **Rationale**: One documented shape makes every container reviewable the same way (FR-007,
  SC-003). Tests stay in the block's `tests` folder (FR-009).
- **Alternatives considered**: A `_template` folder to copy (would appear to be a container
  and breaks "every folder under `containers` is a container").

## R9. Shared contracts

- **Decision**: `src/shared/` holds one folder per published contract, named
  `<owner>-<contract>`. The first is `src/shared/platform-api/`, owned by the Platform and
  consumed by the Client, the Staff Manager and the Staff SDK.
- **Rationale**: The owner prefix makes ownership visible from the path (FR-008). A single
  contract folder covers today's only cross-block interface, the Platform's HTTPS API.
- **Alternatives considered**: Grouping contracts by consumer (duplicates the owner's
  contract); one flat folder of files (hides ownership).

## R10. Test layout

- **Decision**: Every block has `tests/unit`, `tests/integration` and `tests/contract`.
- **Rationale**: Implements the clarified per-block test layout and the three test kinds
  required by Principle VII.
- **Alternatives considered**: Co-located tests (rejected in clarification).

## R11. Placeholders and existing files

- **Decision**: A `README.md` in each layout folder is the only placeholder. `src/.gitkeep` is
  removed because `src/README.md` replaces it. The root `tests/` folder is kept, and the root
  README is updated to say that block tests live inside each block and the root folder is
  reserved for future cross-block end-to-end tests. A repository-root `.gitignore` is kept
  with ignore patterns only (build output, dependencies, OS and editor files for the planned
  .NET, Node and Python stacks). It deliberately omits the .NET `packages/` pattern so
  `src/client/packages/` stays tracked.
- **Rationale**: A README both keeps the folder in version control and documents it
  (FR-010). Removing or repurposing the root `tests/` folder is outside this feature's `src`
  scope. The `.gitignore` is required by `/speckit-implement`'s project setup verification
  for git repositories; it holds no application code, project scaffolding or pipeline
  configuration, so it stays within FR-012.
- **Alternatives considered**: `.gitkeep` files (no documentation value); deleting the root
  `tests/` folder (out of scope).

## R12. Superseded specification

- **Decision**: Add a "Superseded by" note to
  [Organize Source Folders](../20261216-221706-organize-source-folders/spec.md); leave its
  other artifacts unchanged.
- **Rationale**: Prevents contributors from implementing the older, conflicting tasks.
- **Alternatives considered**: Deleting the old spec (loses decision history).
