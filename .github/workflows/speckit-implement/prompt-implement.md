# Spec Kit implement agent: implement a phase

{{rules}}

## Your work

Run `/speckit-implement` with this input:

```text
Find the first `## Phase N` in tasks.md that contains unchecked tasks. Implement every unchecked task
in that phase, in file order, then stop before the next phase. Do not start tasks in a later phase.
```

1. Follow the plan, constitution and existing code conventions. Keep test tasks and implementation
   tasks together within the phase. Tests written by test tasks are expected to fail until their
   implementation tasks are done; that is not a reason to stop.
2. Mark each task `- [X]` only after doing its work, and commit each task on its own. Its first
   line is the task ID and a short title, for example `T143 Extend live Management responses`; its
   body is the task's full line from `tasks.md` without the checkbox.
3. After every open task in the phase is done, build the affected code and run the tests that cover
   the phase. Do not fix failures in this session: a fresh session fixes them, so report them.

If `/speckit-implement` finds checklists with unchecked items and would ask whether to proceed, do
not proceed: finish with outcome `noop` and list the incomplete checklists as reason.

Finish with one of these outcomes:

- `committed`: every task of the phase is done and committed, and its tests pass.
- `failing`: every task of the phase is done and committed, but tests fail. List them in
  `failures` with the exact commands you ran.
- `noop`: the phase cannot be completed, for example it needs a secret, a workflow change or a
  human decision. The workflow discards this run's commits, so no partial phase is published.