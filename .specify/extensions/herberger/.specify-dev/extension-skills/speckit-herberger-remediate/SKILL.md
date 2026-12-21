---
name: speckit-herberger-remediate
description: Fix the HIGH and MEDIUM findings from the latest /speckit-analyze report,
  all at once or one by one.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.2.0
---

# Herberger Remediate Skill

# Remediate

Runs after the native analyze command. Applies edits that resolve every HIGH and MEDIUM finding in
the analysis report, then recommends the one Spec Kit command to run next.

## User Input

```text
$ARGUMENTS
```

The input is optional. Recognize these forms and ignore anything else:

- `mode=all` or `mode=each`: use that mode without asking.
- One or more finding IDs (for example `I1 C1`): limit remediation to those findings. Only IDs with
  HIGH or MEDIUM severity are eligible.

## Rules

- Work from the most recent `## Specification Analysis Report` in this conversation. Never run
  `/speckit-analyze` yourself: it triggers this command again. If there is no report, report
  outcome `none` and recommend `/speckit-analyze`.
- This command is the approval that analyze asks for in its "Offer Remediation" step. Do not ask
  that question again.
- Fix only findings with severity HIGH or MEDIUM. List LOW findings as optional and CRITICAL findings
  as unresolved; do not edit for them.
- Edit only files inside the feature directory the report analyzed (for example `spec.md`,
  `plan.md`, `tasks.md`, `research.md`, `data-model.md`, `quickstart.md`, `contracts/`). Never edit
  `.specify/memory/constitution.md`, source code, or other features. If a fix needs such an edit,
  skip the finding and say why.
- Follow the report's recommendation for each finding unless it is ambiguous or wrong; then choose
  the smallest edit that resolves the finding and explain the deviation.
- Make each edit complete: when you change a term, name, count or requirement, also update every
  other place in the feature directory that states the same fact, so the documents agree.
- Never uncheck, delete or renumber completed tasks (`[X]`). Never invent requirements, decisions
  or results; if resolving a finding needs a decision only the user can make, skip it and say what
  is needed.
- Preserve each document's existing structure, headings and formatting.

## Steps

1. Locate the report and the feature directory it analyzed (the directory containing the analyzed
   `spec.md`, `plan.md` and `tasks.md`). Build the work list: every HIGH and MEDIUM finding,
   limited to the IDs given in the input, in report order (HIGH first). If the work list is empty,
   report outcome `none` and go to step 5.
2. Choose the mode. If the input sets `mode`, use it. Otherwise ask the user, with **All at once**
   as the default option:
   - **All at once** (`all`): apply every fix in the work list in one pass.
   - **One by one** (`each`): approve each fix separately.
   If the user cannot be asked (for example in an unattended run), use `all`.
3. Apply the fixes.
   - `all`: read the affected files, apply all edits, then list each finding with the files changed.
   - `each`: for each finding in order, show its ID, severity, summary and the exact proposed edit
     (file, before and after), then ask the user to **Apply** (default), **Skip** or **Adjust**.
     For Adjust, revise the edit with the user's guidance and ask again. Apply only approved edits.
4. Check for stale documents. Spec Kit derives documents in this order:
   `spec.md` → plan artifacts (`plan.md`, `research.md`, `data-model.md`, `contracts/`,
   `quickstart.md`) → `tasks.md` → implementation. A downstream document is stale when an applied
   edit changed something it was derived from (a requirement, success criterion, user story,
   design decision, entity or field) and you did not bring it fully in line in step 3. Wording-only
   edits that you propagated everywhere do not make anything stale.
5. Choose exactly one next command, using the first case that applies:
   - No report in the conversation: `/speckit-analyze`.
   - Plan artifacts are stale: `/speckit-plan`, with arguments naming the remediated finding IDs
     and what changed in the spec.
   - `tasks.md` is stale and no task is checked (`[X]`): `/speckit-tasks`, with arguments naming
     the remediated finding IDs.
   - `tasks.md` or the implementation is stale and some tasks are checked: `/speckit-converge`,
     with arguments naming what changed, so completed work is kept and only missing work is added.
   - Any fix was applied: `/speckit-analyze`, with arguments asking it to confirm the remediated
     IDs are resolved.
   - Otherwise, with unchecked tasks remaining and no CRITICAL findings: `/speckit-implement`.
   - Otherwise: no command.

## Output

Write a short summary:

- **Fixed**: each finding ID with a one-line description of the edit and the files changed.
- **Skipped**: each finding ID with the reason (user skipped, needs a decision, outside the
  feature directory).
- **Not in scope**: CRITICAL findings (unresolved) and LOW findings (optional), by ID.
- **Stale**: the documents found stale in step 4 and why, or "none".

Then give the next command from step 5 in its own fenced `text` code block, ready to copy and
paste, with one sentence explaining why. Omit the code block when there is no next command.

End your response with this line:

```text
REMEDIATE_OUTCOME=<fixed|partial|none>
```

Use `fixed` when every finding in the work list was fixed, `partial` when some were skipped, and
`none` when nothing was fixed.
