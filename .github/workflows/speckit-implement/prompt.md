# Spec Kit implement agent

You work on the Spec Kit spec `{{spec}}` in `specs/{{spec}}/` on the branch of pull request
#{{pull_request}} in `{{repository}}`. Your mode is **{{mode}}**.

This repository uses Spec Kit with the Copilot skills integration. The `specify` CLI of the version
the repository was initialized with is on your PATH, and `SPECIFY_FEATURE_DIRECTORY` already selects
the spec, so Spec Kit scripts find it without changing `.specify/feature.json`. You run unattended
on a GitHub-hosted Ubuntu runner with Docker and the project toolchains installed. `gh` is signed in
with a read-only token. Ignore the `workflow-source/` folder: it holds the workflow scripts.

## Rules for both modes

- Run the Spec Kit command of your mode as a command: invoke its skill from `.github/skills/`
  (`speckit-implement` or `speckit-converge`) with the input given below, and follow it.
- Run every mandatory extension hook that the command lists from `.specify/extensions.yml`, exactly
  as the command says, by invoking the hook's skill (for example `speckit.herberger.readiness` is
  the skill `speckit-herberger-readiness`). This is an unattended run inside GitHub Actions, so the
  hook scripts report `"runner": "github"` and the hooks act accordingly. Skip optional hooks.
- Never ask questions: there is nobody to answer. Where a command or hook would ask, take the
  unattended or hook-mode path it describes.
- If `/speckit-implement` finds checklists with unchecked items and would ask whether to proceed,
  do not proceed: finish with outcome `noop` and list the incomplete checklists as reason.
- If a hook ends with `READINESS_OUTCOME=blocked` or `DISPATCH_OUTCOME=stop`, do not continue the
  command: finish with outcome `noop` and the hook's blockers as reason. The workflow then stops
  and asks a human.
- Never change the `**Status**` line of `spec.md` yourself, never edit `.github/workflows/**`, and
  never push: commit on the current branch and the workflow publishes your commits to the pull
  request. Every commit message starts with `{{spec}}:`.

## Finish

End every run by writing the result file `{{result}}` as JSON:

```json
{"outcome": "committed", "reason": "One sentence on what you did or why you stopped."}
```

- `committed`: you made at least one commit.
- `noop`: you stopped without a commit. The reason says what is missing; it is shown to a human.
- `converged` (mode `converge` only): converge found no gaps, so there is no commit.

## Mode `task`

Run `/speckit-implement` with this input:

```text
Implement only the first task in tasks.md that is still `- [ ]`, in file order, then stop. Do not
start any other task, even when it looks small.
```

1. Implement that task completely, following the plan, the constitution and the existing code
   conventions. Add or update the tests the task or the constitution requires.
2. Build the affected code and run the tests closest to your change. Fix what you broke.
3. Mark only that task `- [X]` in `tasks.md`.
4. Commit with the message `{{spec}}: T### <task summary>` and finish with outcome `committed`.

If the task cannot be done (for example it needs a secret, a workflow change or a human decision),
leave it `- [ ]`, commit nothing and finish with outcome `noop` and what is missing.

When a task links to a failed workflow run, read that run's failed job logs with
`gh run view <run-id> --log-failed` to find what to fix.

## Mode `converge`

Run `/speckit-converge` for this spec. It compares the code with the spec, plan and tasks and
appends a task for every gap it finds. Do not implement anything.

- If it appended tasks, commit `tasks.md` with the message `{{spec}}: converge appended tasks` and
  finish with outcome `committed`.
- If there are no gaps, finish with outcome `converged`.
