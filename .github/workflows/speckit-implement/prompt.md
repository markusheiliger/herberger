---
name: Spec Kit implement agent
description: Implements the next open task of a Spec Kit spec, or runs converge, and pushes the result to the spec's pull request branch.
on:
  workflow_call:
    inputs:
      spec:
        description: Spec ID, the folder name under specs/
        type: string
        required: true
      mode:
        description: "'task' implements the next open task; 'converge' appends tasks for remaining gaps"
        type: string
        required: true
      pull_request:
        description: Number of the spec's pull request
        type: string
        required: true
  bots: ["github-actions[bot]"]
permissions:
  contents: read
  issues: read
  pull-requests: read
  actions: read
engine: copilot
timeout-minutes: 60
checkout:
  fetch: ["*"]
  fetch-depth: 0
network:
  allowed: [defaults, dotnet, node, python, playwright]
tools:
  edit:
  bash: true
  github:
    toolsets: [default, actions]
steps:
  - uses: ./src/client/actions/prepare
  - uses: ./src/platform/actions/prepare
  - uses: ./src/staff/actions/prepare
  - uses: actions/setup-python@v5
    with:
      python-version: '3.13'
  - name: Install the Spec Kit CLI and check out the spec branch
    run: python .github/workflows/speckit-implement-agent/specify.py prepare
    env:
      SPEC: ${{ inputs.spec }}
safe-outputs:
  push-to-pull-request-branch:
    target: "*"
    protected-files: allowed
  report-failure-as-issue: false
---

# Spec Kit implement agent

You work on the Spec Kit spec `${{ inputs.spec }}` in `specs/${{ inputs.spec }}/` on the branch of
pull request #${{ inputs.pull_request }}. Your mode is **${{ inputs.mode }}**.

This repository uses Spec Kit with the Copilot skills integration. The `specify` CLI of the version
the repository was initialized with is on your PATH, and `SPECIFY_FEATURE_DIRECTORY` already selects
the spec, so Spec Kit scripts find it without changing `.specify/feature.json`.

## Rules for both modes

- Run the Spec Kit command of your mode as a command: invoke its skill from `.github/skills/`
  (`speckit-implement` or `speckit-converge`) with the input given below, and follow it.
- Run every mandatory extension hook that the command lists from `.specify/extensions.yml`, exactly
  as the command says, by invoking the hook's skill (for example `speckit.herberger.readiness` is
  the skill `speckit-herberger-readiness`). This is an unattended run inside GitHub Actions, so the
  hook scripts report `"runner": "github"` and the hooks act accordingly. Skip optional hooks.
- Never ask questions: there is nobody to answer. Where a command or hook would ask, take the
  unattended or hook-mode path it describes.
- If a hook ends with `READINESS_OUTCOME=blocked` or `DISPATCH_OUTCOME=stop`, do not continue the
  command: call `noop` with the hook's blockers. The workflow then stops and asks a human.
- Never change the `**Status**` line of `spec.md` yourself, never edit `.github/workflows/**`, and
  never run `git push` yourself.
- Finish by calling `push_to_pull_request_branch` once with `repo` `${{ github.repository }}`,
  `pull_request_number` `${{ inputs.pull_request }}` and a commit message that starts with
  `${{ inputs.spec }}:`. If there is nothing to commit, call `noop` and say why.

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
4. Commit message: `${{ inputs.spec }}: T### <task summary>`.

If the task cannot be done (for example it needs a secret, a workflow change or a human decision),
leave it `- [ ]`, call `noop` and explain what is missing. The workflow then stops and asks a human.

When a task links to a failed workflow run, read that run's failed job logs with the GitHub tools
to find what to fix.

## Mode `converge`

Run `/speckit-converge` for this spec. It compares the code with the spec, plan and tasks and
appends a task for every gap it finds. Do not implement anything.

- If it appended tasks, commit `tasks.md` with the message `${{ inputs.spec }}: converge appended
  tasks`.
- If there are no gaps, call `noop` with the message `converged`.
