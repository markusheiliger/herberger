# Agent: implement a phase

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
3. The spec folder is your input, not your output: `spec.md`, `plan.md`, `research.md`,
   `data-model.md`, `contracts/`, `quickstart.md` and the spec's other files are written by
   `/speckit-plan` and corrected only when a reviewer asks for it. In `specs/{{spec}}/` change only
   the checkboxes of `tasks.md`; the workflow rejects any other change under `specs/`. When a task
   asks you to edit one of those documents, do the task's code and test work, leave the document
   unchanged, mark the task done and say in the commit body which document change you left for
   review. A task that only edits documents is then a commit of its checkbox alone. Only in a
   `Review fixes` phase, whose tasks a reviewer requested, do a task's edits to this spec's documents
   (never the `**Status**` line).
4. After every open task in the phase is done, build the affected code and run the tests that cover
   the phase. Do not fix failures in this session: a fresh session fixes them, so report them.

If `/speckit-implement` finds checklists with unchecked items and would ask whether to proceed, do
not proceed: finish with outcome `noop` and list the incomplete checklists as reason.

Finish with one of these outcomes:

- `committed`: every task of the phase is done and committed, and its tests pass.
- `failing`: every task of the phase is done and committed, but tests fail. List them in
  `failures` with the exact commands you ran.
- `noop`: the phase cannot be completed, for example it needs a secret, a workflow change or a
  human decision. The workflow discards this run's commits, so no partial phase is published.