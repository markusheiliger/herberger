---
name: speckit-herberger-readiness
description: Check that a spec is consistent, its dependencies are declared, and it
  is published as Ready before implementation.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.6.0
---

# Herberger Readiness Skill

# Readiness

Runs before the native implement command and can be run on its own while authoring. Decides
whether the spec can be implemented. The checks never change anything; the only write is the
user-approved publishing step at the end.

## User Input

```text
$ARGUMENTS
```

The input is optional. It may name a feature directory; otherwise use the active feature. In hook
mode it is the implement command's input: recognize the word `github` and ignore everything else.

## Modes

- **Hook mode**: you were started from the pre-execution hooks of `/speckit-implement`, or the run
  is unattended (for example on GitHub). Never ask questions and never write anything.
- **Manual mode**: the user ran `/speckit-herberger-readiness` directly.

When the script reports `"runner": "github"`, this is an unattended step of the Spec Kit implement
workflow, which checked the spec before it started and owns the branch and status. Use hook mode,
skip steps 2, 3 and 5, and take the script's `ready` and `spec_blockers` as final.

## Steps

1. Run `python3 .specify/extensions/herberger/scripts/specs.py ready <feature directory>` from the project root and parse the JSON it prints. A
   non-zero exit code means the spec is not ready; the JSON is still printed.
2. Check consistency. Apply the detection passes of the `speckit-analyze` skill (duplication,
   ambiguity, underspecification, constitution alignment, coverage gaps, inconsistency) to
   `spec.md`, `plan.md` and `tasks.md`, reading its instructions but **not** running
   `/speckit-analyze` itself, which would start remediation. Every CRITICAL or HIGH finding, and
   every MEDIUM finding that leaves an implementation decision open, is a spec blocker.
3. Check prose dependencies. Read the spec folder for statements that rely on another spec's
   contracts or capabilities without linking it. Each one is a spec blocker naming the sentence,
   its file and the spec it relies on. There is no waiver: it is resolved only by linking the spec
   and declaring it in `## Dependencies`, or by rewording the sentence.
4. Combine the blockers. Spec blockers are the script's `spec_blockers` plus the findings from steps
   2 and 3. When the input contains `github`, the script's `github_blockers` are spec blockers too:
   GitHub implementation cannot push tasks that change `.github/workflows/`. Otherwise report them
   as warnings. Publishing blockers are the script's `publishing_blockers`. The spec is ready only
   when both lists are empty.
5. In manual mode only, when there are no spec blockers and the publishing blockers are only the
   `Draft` status and unpublished git state, ask:
   "Mark **<title>** as Ready, then commit and push `<path>`?"
   - If the user confirms, run `python3 .specify/extensions/herberger/scripts/specs.py status <feature directory> Ready`, commit only the spec
     folder with a message like `Mark <title> ready`, push the current branch, then run step 1
     again and report its publishing blockers.
   - If the user declines, change nothing.

## Output

Report in this order:

- **Spec blockers**: each with its file and line where known and the fix.
- **Publishing blockers**: each with the fix.
- **Warnings**: from the script, if any.

Then give the one recommended next action in its own fenced `text` block: the command to run, or
the edit to make. Do not offer alternatives.

End your response with this line:

```text
READINESS_OUTCOME=<ready|blocked>
```

When the outcome is `blocked` in hook mode, `/speckit-implement` must stop and not start
implementation.
