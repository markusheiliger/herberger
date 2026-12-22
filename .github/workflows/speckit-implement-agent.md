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
safe-outputs:
  push-to-pull-request-branch:
    target: "*"
    protected-files: allowed
  report-failure-as-issue: false
---

# Spec Kit implement agent

You work on the Spec Kit spec `${{ inputs.spec }}` in `specs/${{ inputs.spec }}/` on the branch of
pull request #${{ inputs.pull_request }}. Your mode is **${{ inputs.mode }}**.

## Rules for both modes

- Read `.specify/memory/constitution.md`, and the spec's `spec.md`, `plan.md` and `tasks.md`, plus
  any other documents in the spec folder that the task refers to.
- Skip every extension hook (`.specify/extensions.yml`): the readiness, dispatch and complete hooks
  are handled by the Spec Kit implement workflow, not by you.
- Never change the `**Status**` line of `spec.md`, never edit `.github/workflows/**`, and never run
  `git push` yourself.
- Finish by calling `push_to_pull_request_branch` once with `pull_request_number`
  `${{ inputs.pull_request }}` and a commit message that starts with `${{ inputs.spec }}:`. If
  there is nothing to commit, call `noop` and say why.

## Mode `task`

Follow `.github/skills/speckit-implement/SKILL.md` for **one task only**: the first task in
`tasks.md` that is still `- [ ]`, in file order.

1. Implement that task completely, following the plan, the constitution and the existing code
   conventions. Add or update the tests the task or the constitution requires.
2. Build the affected code and run the tests closest to your change. Fix what you broke. Do not
   start other tasks, even when they look small.
3. Mark only that task `- [X]` in `tasks.md`.
4. Commit message: `${{ inputs.spec }}: T### <task summary>`.

If the task cannot be done (for example it needs a secret, a workflow change or a human decision),
leave it `- [ ]`, call `noop` and explain what is missing. The workflow then stops and asks a human.

When a task links to a failed workflow run, read that run's failed job logs with the GitHub tools
to find what to fix.

## Mode `converge`

Follow `.github/skills/speckit-converge/SKILL.md` for this spec. Compare the code with the spec,
plan and tasks, and append a task for every gap you find. Do not implement anything.

- If you appended tasks, commit `tasks.md` with the message `${{ inputs.spec }}: converge appended
  tasks`.
- If there are no gaps, call `noop` with the message `converged`.
