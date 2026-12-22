---
name: speckit-herberger-complete
description: Mark a spec Implemented once every task is done and /speckit-converge
  finds no gaps.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.6.0
---

# Herberger Complete Skill

# Complete

Runs after the native implement command and after the native converge command. Sets the spec's
`**Status**` to `Implemented` only when converge confirms nothing is missing, and back to `Ready`
when converge adds work to a spec.

## User Input

```text
$ARGUMENTS
```

The input is optional. It may name a feature directory; otherwise use the active feature.

## Rules

- Change only the `**Status**` field of the feature's `spec.md`, and only through the script.
- Never commit or push; the change is part of the implementation's own commit or pull request.
- Never start `/speckit-implement` yourself.

## Steps

1. Run `python3 .specify/extensions/herberger/scripts/specs.py parse <feature directory>` from the project root and read `status`, `runner` and
   `tasks` (`done` and `open`) from the JSON it prints.
2. If `runner` is `github`, the Spec Kit implement workflow runs Converge as its own step and sets
   the status after Build and test passes. Only report the status and the open task count, then
   stop: do not run `/speckit-converge` and do not change the status.
3. Otherwise, find which command you ran after:
   - **After implement**: if any task is open, report the open count and stop. If every task is
     done, run `/speckit-converge` for the feature. Its own hook runs this command again.
   - **After converge**: read its outcome from the convergence report in this conversation.
     - `converged` with no open tasks: run `python3 .specify/extensions/herberger/scripts/specs.py status <feature directory> Implemented`.
     - `tasks_appended`: if the status is `Implemented`, run
       `python3 .specify/extensions/herberger/scripts/specs.py status <feature directory> Ready`. Recommend `/speckit-implement` for the new tasks.

## Output

State the status before and after, and the open task count. When work remains, give
`/speckit-implement` in its own fenced `text` block as the next command.
