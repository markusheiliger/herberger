---
name: speckit-herberger-dispatch
description: 'Choose where /speckit-implement runs: locally or on GitHub, asking when
  not given.'
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.8.0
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

The input is the implement command's input. Recognize the word `github` or `local` and ignore
everything else.

## Choosing the mode

1. If the input contains `github` or `local`, use that mode.
2. Otherwise, if the run is unattended (for example in GitHub Actions, where the environment
   variable `GITHUB_ACTIONS` is `true`), use `local`.
3. Otherwise ask the user, before running any script: "Where should **<spec title>** be
   implemented?", with these options:
   - **Locally** (`local`, default): implement in this session.
   - **On GitHub** (`github`): request implementation on GitHub; nothing is implemented here.
   Use the answer as the mode. When the answer is `github`, first run
   `python3 .specify/extensions/herberger/scripts/specs.py ready <feature directory>` (readiness
   only checked `github_blockers` when the input named `github`): if its `github_blockers` is not
   empty, list them, say that implementation on GitHub cannot push these tasks, and report outcome
   `stop` without running the dispatch script.

## Rules

- Never change a `speckit:status:*` label. `speckit:status:implementing` means implementation is
  running on GitHub and is set only by the GitHub workflows.
- Never stop a local run because of GitHub state; warn instead.

## Steps

Run the script for the chosen mode below. If its JSON reports `"runner": "github"`, this run
already is the GitHub implementation: the script changed nothing, so report outcome `local`, which
lets `/speckit-implement` continue in this session, and skip the rest of that mode.

- **`local`**: run `python .specify/extensions/herberger/scripts/dispatch.py local <feature directory>` from the project root and parse the JSON it
  prints. It sets `speckit:implement:local` on the spec's issue (removing
  `speckit:implement:github`) and comments who started.
  - If `implementing` is true, warn that implementation is already running on GitHub and link `url`.
  - If `status` is `skipped`, report `message` as a warning.
  - Report outcome `local`.
- **`github`**: run `python .specify/extensions/herberger/scripts/dispatch.py github <feature directory>` and parse the JSON. It sets
  `speckit:implement:github` (removing `speckit:implement:local`). When the issue still has
  `speckit:status:implementing` or `speckit:status:failed` but its latest spec pull request was
  closed without merging, it first resets the status to `speckit:status:ready`, so the request
  survives orchestrate's cancellation cleanup. The Spec Kit orchestrate
  workflow then starts implementation on GitHub right away, once the issue is
  `speckit:status:ready` and every Blocked by issue is closed as completed.
  - Link `url` and say where to follow progress: the issue and, once created, its draft pull
    request.
  - If `status` is `skipped`, report `message` and say implementation on GitHub was not requested.
  - Report outcome `stop`: nothing is implemented locally.

## Output

End your response with this line:

```text
DISPATCH_OUTCOME=<local|stop>
```

When the outcome is `stop`, `/speckit-implement` must stop and not implement locally.
