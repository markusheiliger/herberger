---
name: speckit-herberger-remediate
description: Fix the CRITICAL and HIGH findings from the latest /speckit-analyze report,
  all at once or one by one.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.6.0
---

# Herberger Remediate Skill

# Remediate

Runs after the native analyze command. Applies edits that resolve every CRITICAL and HIGH finding in
the analysis report, then recommends the one Spec Kit command to run next.

## User Input

```text
$ARGUMENTS
```

The input is optional. Recognize these forms and ignore anything else:

- `mode=all` or `mode=each`: use that mode without asking.
- One or more finding IDs (for example `I1 C1`): limit remediation to those findings. Only IDs with
  CRITICAL or HIGH severity are eligible.

## Rules

- Work from the most recent `## Specification Analysis Report` in this conversation. Never run
  `/speckit-analyze` yourself: it triggers this command again. If there is no report, say so and
  recommend `/speckit-analyze`.
- This command is the approval that analyze asks for in its "Offer Remediation" step. Do not ask
  that question again.
- Fix only findings with severity CRITICAL or HIGH. List MEDIUM and LOW findings as optional; do not
  edit for them. A CRITICAL constitution conflict is resolved by changing the feature's documents,
  never by weakening or reinterpreting the principle.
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
   `spec.md`, `plan.md` and `tasks.md`). Build the work list: every CRITICAL and HIGH finding,
   limited to the IDs given in the input, in report order (CRITICAL first). If the work list is empty,
   say that there is nothing to fix and go to step 5.
2. Choose the mode. If the input sets `mode`, use it. Otherwise ask the user, with **All at once**
   as the default option:
   - **All at once** (`all`): apply every fix in the work list in one pass.
   - **One by one** (`each`): approve each fix separately.
   If the user cannot be asked (for example in an unattended run), use `all`.
3. Apply the fixes.
   - `all`: read the affected files, apply all edits, then list each finding with the files changed.
   - `each`: for each finding in order, present the finding as described in
     [Presenting a finding](#presenting-a-finding), then ask the user to **Apply** (default),
     **Skip** or **Adjust**. For Adjust, revise the edit with the user's guidance, present the
     revised edit, and ask again. Apply only approved edits.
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
   - Otherwise, with unchecked tasks remaining and no unresolved CRITICAL findings: `/speckit-implement`.
   - Otherwise: no command.

## Presenting a finding

In `each` mode the analysis report has usually scrolled out of view, so each finding must stand on
its own. Never refer to a finding, task, requirement or success criterion by its ID alone; always add
a short description of what it is. Write in plain language for someone who has not read the report
recently. Present each finding in this order:

1. **Heading**: position, ID, severity and a plain-language title, for example
   `Finding 2 of 3 · C2 · HIGH: Staff contract tests don't check responses against the contract`.
2. **What's wrong**: one or two sentences explaining the problem. Quote the conflicting or missing
   text from each affected location, naming the file and the section, requirement or task it is in,
   so the user can see the problem without opening the files.
3. **Why it matters**: what goes wrong during implementation, testing or review if it stays as is.
4. **Proposed fix**: for each file, the location and the exact text before and after. Include every
   place you will also update to keep the documents consistent. When you deviate from the report's
   recommendation, say how and why.
5. **If you skip it**: what remains inconsistent or uncovered, and whether a later command (for
   example `/speckit-implement`) is likely to stumble over it.
6. **Alternatives** (only when a reasonable different fix exists): each with its main trade-off.

Then ask for the decision. The question must also stand on its own: include the ID and the
plain-language title (for example "Apply the fix for C2, Staff contract tests don't check
responses?"), not the ID alone.

## Output

Write a short summary:

- **Fixed**: each finding ID with a one-line description of the edit and the files changed.
- **Skipped**: each finding ID with the reason (user skipped, needs a decision, outside the
  feature directory).
- **Not in scope**: MEDIUM and LOW findings (optional), each by ID with a short description.
- **Stale**: the documents found stale in step 4 and why, or "none".

Then give the next command from step 5 in its own fenced `text` code block, ready to copy and
paste, with one sentence explaining why. Omit the code block when there is no next command.
