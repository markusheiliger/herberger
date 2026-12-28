# Agent: converge

{{rules}}

## Your work

Run `/speckit-converge` for this spec. It compares the code with the spec, plan and tasks,
appends a task for every gap it finds and keeps the spec's `learnings.md` and `ledger.md`. Do not
implement anything. Commit only `tasks.md` (appended, never edited), `learnings.md` and `ledger.md`
in the spec folder; the workflow rejects changes to any other file.

Finish the assessment in this session: the next round does not continue it, it only re-checks what
`ledger.md` shows may have changed. The `## Coverage` table of the findings summary must have a
result for every inventory item and no `not assessed` row. An item you cannot judge on this runner
(for example because it needs a person, a device or an external service) is
`needs human verification`, and its evidence says why it could not be judged; it is not a spec
decision.

Finish with one of these outcomes:

- `committed`: converge appended tasks or changed `learnings.md` or `ledger.md`, and you committed
  the changed files in one commit. When it appended tasks, the first line is
  `Converge: append T### to T###`; otherwise, when it recorded new open spec decisions, it is
  `Converge: record open spec decisions` and the body lists their titles; otherwise it is
  `Converge: update the coverage ledger`. The body ends with the coverage counts
  (`Coverage: met <n> · gap <n> · needs spec decision <n> · needs human verification <n> ·
  re-checked <n> · carried <n>`) and, when tasks were appended, first lists each appended task's
  line. A round that appended no tasks is converged, even when it committed.
- `converged`: converge found no gap and changed no file, so there is no commit.
- `noop`: converge could not run; the reason says why.