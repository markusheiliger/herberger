---
name: speckit-herberger-readiness
description: Before implementation, analyze the spec, set it Ready, and commit and
  push its folder with approval.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.7.0
---

# Herberger Readiness Skill

# Readiness

Runs as the first pre-execution hook of `/speckit-implement` in a session. Makes sure the spec is free of open issues, marked `Ready`, and committed and pushed, so
implementation always starts from the published spec. It writes only the spec's `**Status**` field
and a commit of the spec folder.

## User Input

```text
$ARGUMENTS
```

The input is the implement command's input. Recognize the word `github` and ignore everything
else. A feature directory named in the input selects the spec; otherwise use the active feature.

## GitHub runs

Inside GitHub Actions (the environment variable `GITHUB_ACTIONS` is `true`), the hook is skipped:
the Spec Kit workflows start implementation only for a spec that is already `Ready` and published,
and they own the branch and status. Run no step, change nothing, and end with
`READINESS_OUTCOME=ready`.

## Steps

1. **Check the basics.** Run `python3 .specify/extensions/herberger/scripts/specs.py ready <feature directory>` from the project root and parse
   the JSON it prints. A non-zero exit code is expected while the status or publishing is
   incomplete; the JSON is still printed. Spec blockers are its `spec_blockers` (missing artifacts,
   spec errors, a superseded spec, no tasks); when the input contains `github`, its
   `github_blockers` are spec blockers too (GitHub implementation cannot push tasks that change
   `.github/workflows/`), otherwise report them as warnings. If there are spec blockers, stop with
   outcome `blocked`.
2. **Analyze.** Run the analysis of the `speckit-analyze` skill on the spec (its steps 1 to 6) and
   print its `## Specification Analysis Report`. Do not run its Offer Remediation step or its
   `after_analyze` hooks: readiness decides what happens next. Also check the spec folder for
   statements that rely on another spec's contracts or capabilities without linking it and
   declaring it in `## Dependencies`; report each as a finding with severity HIGH.
   An open issue is a CRITICAL or HIGH finding, or a MEDIUM finding that leaves an implementation
   decision open. If there are open issues, stop with outcome `blocked` and recommend the prompt
   that addresses them:
   - any CRITICAL or HIGH finding: `/speckit-herberger-remediate <IDs>`, naming those findings;
   - otherwise: `/speckit-clarify <the open decisions>`, naming each decision to make.
   Other MEDIUM and LOW findings do not block; list them as optional.
3. **Mark Ready.** If `**Status**` is anything other than `Ready` (`Draft`, or `Implemented` when
   work is implemented again), run `python3 .specify/extensions/herberger/scripts/specs.py status <feature directory> Ready`. Do not ask; this is
   part of starting implementation.
4. **Publish.** Run `python3 .specify/extensions/herberger/scripts/specs.py ready <feature directory>` again. If its `publishing_blockers` report
   uncommitted changes in the spec folder, commits not pushed, or a branch without an upstream,
   ask: "Commit and push `<path>` so **<title>** can be implemented?"
   - If the user approves: stage and commit only the spec folder
     (`git add <path>` and `git commit -m "<message>" -- <path>`, with `Mark <title> ready` when
     step 3 changed the status and `Update <title> spec` otherwise), then push the current branch
     (`git push`, or `git push -u origin <branch>` when it has no upstream). If the push fails,
     report the error and stop with outcome `blocked`.
   - If the user declines, or cannot be asked: stop with outcome `blocked` and say that committing
     and pushing the spec folder is required before implementation. Leave the status change in
     place.
5. **Confirm.** Run `python3 .specify/extensions/herberger/scripts/specs.py ready <feature directory>` a last time. The outcome is `ready` only
   when it reports `ready: true` and no open issues remain; otherwise report what is left and use
   outcome `blocked`.

## Output

Report in this order:

- **Analysis**: the report from step 2.
- **Blockers**: each remaining spec blocker, open issue or publishing blocker with its fix.
- **Changes**: the status change and the commit and push made, if any.
- **Warnings**: from the script, and the optional findings from step 2.

When the outcome is `blocked`, give the one recommended next prompt in its own fenced `text` block.
Never recommend `/speckit-herberger-readiness`: it runs again whenever `/speckit-implement` runs.
When a publishing step is what is left, recommend `/speckit-implement`, which asks for the commit
and push again.

End your response with this line:

```text
READINESS_OUTCOME=<ready|blocked>
```

When the outcome is `blocked`, `/speckit-implement` must stop and not start implementation.
