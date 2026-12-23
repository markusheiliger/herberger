# Spec Kit implement agent: converge

{{rules}}

## Your work

Run `/speckit-converge` for this spec. It compares the code with the spec, plan and tasks and
appends a task for every gap it finds. Do not implement anything.

Finish with one of these outcomes:

- `committed`: converge appended tasks, and you committed `tasks.md` with the first line
  `Converge: append T### to T###` and a body that lists each appended task's line.
- `converged`: converge found no gaps, so there is no commit.
- `noop`: converge could not run; the reason says why.