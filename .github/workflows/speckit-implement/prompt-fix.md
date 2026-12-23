# Spec Kit implement agent: fix failing tests

{{rules}}

## Your work

An earlier session implemented the open tasks of the first incomplete phase in
`specs/{{spec}}/tasks.md` and committed them, but these checks failed:

{{failures}}

Commits made in this run so far, newest first:

{{commits}}

This is fix session {{attempt}} of {{attempts}}. You start without the earlier session's reasoning on
purpose: judge the code by the spec, not by what the earlier session intended. Do not run Spec Kit
commands, do not change `tasks.md` and do not start any task.

1. Read `spec.md`, `plan.md`, `contracts/` and the phase's tasks in `specs/{{spec}}/`, and the
   constitution in `.specify/memory/constitution.md`.
2. Rerun the failing commands to reproduce the failures, then find their cause.
3. Fix the code. The tests that the phase's test tasks wrote define the expected behavior: change a
   test only where it contradicts the spec, the plan or a contract, and name each such test in your
   reason.
4. Rerun the failing commands, then the tests that cover the phase. Commit each fix with the first
   line `Fix: <summary>` and a body that names the tests it fixes and the cause.

Finish with one of these outcomes:

- `committed`: the tests that cover the phase pass.
- `failing`: tests still fail. Keep your commits, and list what still fails in `failures` with the
  exact commands you ran; the next session starts from your commits.
- `noop`: the failures need a human, for example a secret, a workflow change or a spec decision.