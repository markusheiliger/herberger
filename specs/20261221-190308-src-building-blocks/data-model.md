# Data Model: Source Layout by Building Block

This feature has no runtime data. The entities below describe the folder layout and the rules
the [layout contract](contracts/layout.md) and [quickstart](quickstart.md) validate.

## Building Block

- **Fields**: name (`client`, `platform`, `staff`), path (`src/<name>`), areas, tests folder.
- **Relationships**: owns many Areas; owns exactly one Tests Folder; may own Published
  Contracts in the Shared Area; may depend on the Shared Area only.
- **Rules**: exactly three exist (FR-001); never depends on another block's folders (FR-008).

## Area

- **Fields**: path, kind (`app`, `library`, `orchestration`, `infrastructure`, `container`,
  `sdk`), owning block, README.
- **Rules**: one responsibility per area; each Platform area in FR-003 maps to exactly one
  Area; contains no tests, except co-located JavaScript/TypeScript tests allowed by FR-009.

## Tests Folder

- **Fields**: path (`src/<block>/tests`), sub-areas `unit`, `integration`, `contract`.
- **Rules**: exactly one per block, outside all Areas; its README points to any co-located
  JavaScript/TypeScript tests (FR-009).

## Shared Area

- **Fields**: path (`src/shared`), Published Contracts.
- **Rules**: holds contracts only; depends on no building block (FR-008).

## Published Contract

- **Fields**: folder name `<owner>-<contract>`, owning block, consuming blocks.
- **Rules**: lives in the Shared Area; README names its owner and consumers.
- **Instances**: `platform-api` (owner: Platform; consumers: Client, Staff Manager, Staff SDK).

## Analytics Container

- **Fields**: name (lowercase kebab-case), path (`src/staff/containers/<name>`).
- **Rules**: follows the per-container structure in `src/staff/containers/README.md` (FR-007);
  tests live under `src/staff/tests/<kind>/<name>/` once code exists.
- **Instances**: `detector`, `render`.

## Layout README

- **Fields**: purpose, what belongs here, what does not, links (to parent and children).
- **Rules**: one per layout folder (FR-010); MUST NOT claim implementation or qualified
  support (FR-012, Principle IV).
