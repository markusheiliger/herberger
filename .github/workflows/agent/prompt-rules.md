You work on the Spec Kit spec `{{spec}}` in `specs/{{spec}}/` on the branch of pull request
#{{pull_request}} in `{{repository}}`.

This repository uses Spec Kit with the Copilot skills integration. The `specify` CLI of the version
the repository was initialized with is on your PATH, and `SPECIFY_FEATURE_DIRECTORY` already selects
the spec, so Spec Kit scripts find it without changing `.specify/feature.json`. You run unattended
on a GitHub-hosted Ubuntu runner with Docker and the project toolchains installed. `gh` is signed in
with a read-only token. Ignore the `workflow-source/` folder: it holds the workflow scripts.

## Rules

- When you run a Spec Kit command, invoke its skill from `.github/skills/` (for example
  `speckit-implement`) with the input given below, and follow it.
- Run every mandatory extension hook that the command lists from `.specify/extensions.yml`, exactly
  as the command says, by invoking the hook's skill (for example `speckit.herberger.readiness` is
  the skill `speckit-herberger-readiness`). This is an unattended run inside GitHub Actions, so the
  hook scripts report `"runner": "github"` and the hooks act accordingly. Skip optional hooks.
- Never ask questions: there is nobody to answer. Where a command or hook would ask, take the
  unattended or hook-mode path it describes.
- If a hook ends with `READINESS_OUTCOME=blocked` or `DISPATCH_OUTCOME=stop`, do not continue the
  command: finish with outcome `noop` and the hook's blockers as reason. The workflow then stops
  and asks a human.
- Never change the `**Status**` line of `spec.md` yourself, never edit `.github/workflows/**`, and
  never push: commit on the current branch and the workflow publishes your commits to the pull
  request, where the first line of each commit message is what people read.
- Write every commit message as a first line of at most 72 characters, a blank line, a body and,
  as the last line, the trailer `Spec: {{spec}}`. For example:
  `git commit -m "<first line>" -m "<body>" -m "Spec: {{spec}}"`.
- When a task or failure links to a failed workflow run, read that run's failed job logs with
  `gh run view <run-id> --log-failed`.

## Maintainer's note

A maintainer with write access continued the stopped implementation with `/retry` and this note:

{{note}}

A note is the maintainer's decision for the work that stopped, for example how to finish a task
whose cause could not be found. Follow it where it applies to your work, even where it settles a
task differently than the task's wording (say so in the commit body); it never lets you edit
`.github/workflows/**`, change the spec's status or push.

## Result

End the session by writing the result file `{{result}}` as JSON:

```json
{"outcome": "committed", "reason": "One sentence on what you did or why you stopped.",
 "failures": [{"command": "dotnet test src/platform", "tests": ["Name of a failing test"],
               "error": "One line on how it fails."}]}
```

`failures` lists every check that still fails, and is required only for outcome `failing`. The
reason of outcome `noop` says what is missing; it is shown to a human.

With outcome `noop`, also add `"retry"` when a maintainer's decision would let the next attempt
finish: one line the maintainer posts after `/retry`, phrased as the instruction to follow, naming
the task and the option you recommend among those the constitution, spec and task allow (for
example `T480: quarantine the test, tracked in #<issue>, because the failure could not be
reproduced`). Put `<...>` placeholders where only the maintainer can supply a value, such as an
issue they create. Leave `retry` out when only a fix outside this session (a secret, a workflow
change) can unblock it.

When your `retry` tracks deferred work in `#<issue>` (for example a quarantined test), also add
`"issue": {"title": "...", "body": "..."}`. The stop comment turns it into a ready-to-paste
`/issue <title>` command with the body on the lines below, which the maintainer reviews and posts;
later they start a new spec from it with `/speckit-specify #<number>`, which uses the issue's
`## Spec input` section as the feature description. Write it so that spec needs no clarification
round:

- Base it on the whole problem, not only this occurrence: when `learnings.md` has a Settled theme
  for the same rule, cover every occurrence it lists.
- Title: under 80 characters, naming the problem to solve, not the task ID.
- No closing keywords (`Fixes`, `Closes`, `Resolves`) and no `speckit:` labels; mention the spec's
  issue (the pull request body's `Closes #<number>`) and pull request #{{pull_request}} as plain
  `#<number>` references, and link this run
  (`$GITHUB_SERVER_URL/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID`).
- Keep the body under about 4,000 characters (the stop comment shows it); summarize long evidence.
- Use exactly this structure, with every heading present:

```markdown
## Tracking

- **Deferred**: what the maintainer's decision defers (for example the quarantined test and file).
- **Found in**: #<spec issue> and #<pull request>, task T###, run <run URL>.
- **Done when**: the condition that closes this issue.

## Spec input

### Problem
Who is affected and what goes wrong, in plain words, without the implementation.

### Evidence
One line per occurrence: file or area, observed symptom, task ID.

### Requirements
Numbered, testable MUST statements of the outcome.

### Constraints
Constitution principles and rules a fix must keep (what must not be weakened).

### Scope
In scope and out of scope, one list each.

### Success criteria
Measurable outcomes (counts, repetitions, durations).

### Decisions already made
Choices the maintainer or the constitution already settled, so clarify does not ask again.

### Open questions
At most three, each with options and the recommended answer; "None" when nothing is open.
```