# Learnings: [FEATURE NAME]

Kept by `/speckit-converge` (preset `learnings`). It records what converge rounds decided and the
questions the spec leaves open. It is never a source of requirements: tasks trace to `spec.md`,
`plan.md`, the contracts, the constitution or an original task, never to this file.

## Settled themes

<!-- One entry per rule an appended task settled. Later findings the rule covers are not new
work unless the code no longer follows it; another occurrence of the same rule extends the theme.

### Focus during live updates
- **Rule**: When the focused row disappears, focus moves to the next row, else to the list heading.
- **Sources**: FR-015, SC-007
- **Occurrences**: TeamsPage row list, MembersPage row list
- **Tasks**: T157, T243
-->

## Open spec decisions

<!-- One entry per question no source document answers. Converge appends no task for these and
they do not keep converge going; each gets its own review thread on the pull request, which shows
its recommended command. The reviewer's command settles it: `/answer` is recorded under the entry
as `- **Answer**: …`, `/task` becomes a review task, `/issue` a follow-up spec issue.

### OD1: Recovery after a lost save response
- **Quality word**: recoverable
- **Relates to**: FR-016
- **Question**: After a save whose response was lost, does the UI confirm it by re-reading, or ask the user?
- **Evidence**: src/client/…/BackgroundOperations.tsx (first seen in Phase 14)
- **Recommended**: `/answer The UI re-reads the record and confirms the save; it never asks the user.`
-->

## Round log

<!-- One line per round that changed this file:
- 2026-12-26 · Phase 84 · gaps 2 · settled 5 · new open decisions 1
-->
