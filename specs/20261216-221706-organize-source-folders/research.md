# Research: Organize Source Folders

## Decision: Use exactly three source roots

Create `src/client`, `src/platform`, and `src/staff`; do not create a separate Management Web UI directory.

**Rationale**: The clarified specification requires exactly these immediate `src` directories and assigns future Management Web UI source to `src/platform`. In production, the Platform serves that UI; it is not a separate service or container.

**Alternatives considered**:
- Add `src/management-web-ui`: rejected because it violates the exact three-directory requirement and suggests a separate source component.
- Create additional source roots for staff components: rejected because staff ownership is explicitly grouped beneath `src/staff`.

## Decision: Keep staff subcomponents at the specified ownership boundaries

Create `src/staff/manager`, `src/staff/sdk`, and `src/staff/containers`, with `detector` and `render` as distinct children of `containers`.

**Rationale**: This keeps Manager supervision separate from worker processing, gives both workers a shared SDK location, and locates job-specific work in the two required container folders.

**Alternatives considered**:
- Combine Manager and worker code in a common folder: rejected because it obscures their distinct responsibilities.
- Put Detector and Render beside Manager and SDK: rejected because both workers belong under `containers`.

## Decision: Track empty directories with placeholders and document ownership outside `src`

Use `.gitkeep` placeholders until application code exists, and put the component mapping in `docs/source-layout.md`.

**Rationale**: Git does not preserve empty directories. Placeholders make required paths visible in fresh checkouts without scaffolding projects. The ownership guide belongs outside `src` so that `src` has only the required immediate directories.

**Alternatives considered**:
- Add runnable project scaffolds to create the directories: rejected because this is an ownership-only change and must not imply implementation.
- Put ownership documentation under `src`: rejected because it would mix documentation into the exact source layout.

## Decision: Deliver the canonical architecture document and its linked diagram

Include `docs/Herberger-Fundamental-Architecture.md` and its sibling `docs/Herberger-Fundamental-Architecture.svg` in the tracked change, preserving their content and relative image link.

**Rationale**: The spec requires the architecture reference to be available for review. The Markdown references the SVG, so both files must be delivered together for fresh checkouts.

**Alternatives considered**:
- Treat the local Markdown and SVG as baseline files: rejected because they are not currently tracked and would be absent from a fresh checkout.
- Track only the Markdown document: rejected because its linked diagram would be missing.
- Validate only local file existence: rejected because that does not ensure reviewers receive the reference.

## Decision: Do not add contracts or runtime design

No contract artifacts are required for this feature.

**Rationale**: The change creates no external interface, runtime behavior, dependency, access-control rule, initialization step, or deployment unit.

**Alternatives considered**:
- Specify new API or container contracts: rejected because the feature explicitly prohibits changes to runtime contracts or deployment topology.

## Evidence boundary

The feature specification, repository constitution, and [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) guide the review. This plan makes no additional technology or deployment selections.
