---
name: speckit-herberger-dispatch
description: 'Choose where /speckit-implement runs: locally (default) or on GitHub.'
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.4.0
---

# Herberger Dispatch Skill

# Dispatch

Runs before the native implement command, after the readiness check. Decides where the
implementation runs. It is optimistic: it never locks a spec or blocks a local run, because the
user knows what they are doing.

## User Input

```text
$ARGUMENTS
```

The input is the implement command's input. Recognize the word `github` or `local` (default:
`local`) and ignore everything else.

## Rules

- Never change a `speckit:status:*` label. `speckit:status:implementing` means implementation has
  started on GitHub and is set only by the GitHub workflows.
- Never stop a local run because of GitHub state; warn instead.

## Steps

- **`local`**: run `python .specify/extensions/herberger/scripts/dispatch.py local <feature directory>` from the project root and parse the JSON it
  prints. It adds `speckit:local` to the spec's issue and comments who started.
  - If `implementing` is true, warn that implementation already started on GitHub and link `url`.
  - If `status` is `skipped`, report `message` as a warning.
  - Report outcome `local`.
- **`github`**: implementation on GitHub is started by the orchestrate workflow, which does not
  exist yet. Say so, recommend running `/speckit-implement` again without `github` to implement
  locally, and report outcome `stop`.

## Output

End your response with this line:

```text
DISPATCH_OUTCOME=<local|stop>
```

When the outcome is `stop`, `/speckit-implement` must stop and not implement locally.
