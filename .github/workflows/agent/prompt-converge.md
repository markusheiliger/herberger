# Agent: converge

{{rules}}

## Your work

Run `/speckit-converge` for this spec. It compares the code with the spec, plan and tasks,
appends a task for every gap it finds and keeps the spec's `learnings.md`. Do not implement
anything. Commit only `tasks.md` (appended, never edited) and `learnings.md` in the spec folder;
the workflow rejects changes to any other file.

Finish the assessment in this session: the next round starts over and does not continue it. The
`## Coverage` table of the findings summary must have a result for every inventory item and no
`not assessed` row. An item you cannot judge on this runner (for example because it needs an external service)
is `needs spec decision`, and its evidence says why it could not be judged.

Finish with one of these outcomes:

- `committed`: converge appended tasks or updated `learnings.md`, and you committed the changed
  files in one commit. When it appended tasks, the first line is `Converge: append T### to T###` and
  the body lists each appended task's line and ends with the coverage counts
  (`Coverage: met <n> · gap <n> · needs spec decision <n>`); when it only recorded new open spec
  decisions, the first line is `Converge: record open spec decisions` and the body lists their
  titles.
- `converged`: converge found nothing new (no gap and no new open spec decision), so there is
  no commit.
- `noop`: converge could not run; the reason says why.