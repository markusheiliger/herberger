---
name: speckit-converge
description: Assess the codebase against spec.md, plan.md, and tasks.md and append
  remaining work as new tasks.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: github-spec-kit
  source: preset:tuning
  version: 1.2.0
---

# Speckit Converge Skill

## Assess for coverage

> **This section adds to everything below and supersedes it where it says so**, including any
> other section that wraps this command. A round finds every gap it can, not the first one.

1. **Breadth first (step 4).** Check every functional requirement, acceptance scenario, buildable
   success criterion and constitution MUST principle of the intent inventory once against the code
   before looking deeper anywhere. Confirming a gap does not end the assessment.
2. **Recent work last.** Tasks in the newest Convergence phases were just implemented with their
   own regression tests. Assess the areas they did not touch first, and return to their files only
   for inventory items still unassessed.
3. **Code over reproduction.** Judge each item by reading the code and running the existing test
   suites. Reproduce behavior in a browser or a live service only to settle a finding the code
   cannot decide, and at most once per round.
4. **Stated behavior only.** A finding is actionable only when a sentence of the spec, the plan, a
   contract or a constitution MUST principle states the behavior the code misses. A further edge
   case next to a recent convergence fix (another timing overlap, retry ordering or announcement
   variant) that no source states needs a spec decision: report it as such and append no task
   for it. CRITICAL is only for a constitution MUST violation or a gap that breaks baseline
   functionality of a P1 user story; citing a quality principle alone does not make a finding
   CRITICAL.
5. **Coverage table (step 6).** After the findings table, add `## Coverage` with one row per
   inventory item: `ID | Result | Evidence`, where Result is `met`, `gap`, `needs spec decision`,
   `needs human verification` or `not assessed`, and Evidence names the file, test or reason. Every
   `not assessed` row gives its reason. Add the count per result to the summary metrics; the size
   of the inventory alone is not coverage.
6. **Needs human verification.** When the constitution assigns its rules to verification levels,
   assess only the levels it says a single spec covers (for example CI and Documents): leave
   rules verified at merge or at release out of the inventory, and leave out a success criterion
   the spec writes as a release acceptance check, keeping only any automated part it states. An
   item that remains and that the code and the existing tests cannot decide on this machine,
   because judging it needs a person, a device or an environment the runner lacks, is
   `needs human verification`, with that reason. It is neither a gap nor a spec decision: it
   appends no task, records no open decision and is assessed. It is listed for the reviewer
   instead.
7. **Design documents are inputs.** A task you append changes code, tests or build configuration
   so the code meets its sources; it never edits a document of the feature folder (`spec.md`,
   `plan.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`), not even to record
   what the code does. Implementation only reads them and rejects such tasks. When the code and a
   design document disagree:
   - **Gap**: the document states behavior the code misses, and neither `spec.md`, a constitution
     principle nor an earlier task deliberately settled it otherwise. Append a task that changes
     the code.
   - **Design drift**: the code follows `spec.md` and the constitution, and the document
     contradicts them, is outdated, or describes a choice an earlier task deliberately replaced
     (for example a renamed field, another library or a changed status code). It is not a gap and
     appends no task. In the coverage table a requirement the code meets stays `met`; an inventory
     item taken from the drifting document itself is `needs spec decision`. Record it as one open
     spec decision per document, `Design drift: <document>`, listing each section and what the
     code does instead. Its recommended command never edits the document, which would make the
     spec stale: `/answer <why the code is right and the document's wording can stand>` when the
     difference is harmless, `/issue <title>` for a follow-up spec that corrects the document
     when readers would be misled, or `/task <code change>` when the document is right after all.
     A known drift decision is not recorded again.
8. **Converged (step 7).** In addition to any other condition for the converged outcome in this
   command, it requires that no coverage row is `not assessed`. A round without actionable
   findings that still has `not assessed` rows leaves `tasks.md` unchanged and reports
   "Incomplete: <n> items not assessed" with their IDs instead of "✅ Converged".


## Coverage ledger

> **This section adds to the steps below and supersedes them where it says so.** The core
> Operating Constraints say the only write is appending to `tasks.md`; this preset also allows
> creating and rewriting `FEATURE_DIR/ledger.md`. Every other constraint still applies: never
> modify `spec.md`, `plan.md`, existing tasks or application code.

`FEATURE_DIR/ledger.md` records, for every item of the intent inventory, its last result, the
files and tests that result rests on, and the commit it was checked at. A round uses it to re-check
only what may have changed instead of judging unchanged code again. It is bookkeeping: never a
source of requirements and never a `source-ref`.

### Choose what to re-check (before step 4)

Read `ledger.md` if it exists; if it does not, re-check every item. Before changing any file, note
the **assessed commit**: the full SHA of `git rev-parse HEAD`, the code this round judges. For each
distinct `Checked at` commit in the ledger, list the files changed since it
(`git diff --name-only <checked-at> HEAD`). Re-check an inventory item in step 4 when any of these
holds:

- it has no ledger row, or its row's `Checked at` commit is unknown to git;
- its result is `gap` or `not assessed`;
- a file or test in its Evidence changed or no longer exists;
- the source it traces to (`spec.md`, `plan.md`, a contract or the constitution) changed;
- a changed file is the evidence of no row: re-check the items whose behavior that file implements.

Carry every other row forward unchanged: its result stands without reading its code again. In the
coverage table, a carried row's Evidence reads `carried from <checked-at>`. Add the counts of
re-checked and carried items to the summary metrics.

### Rewrite ledger.md (after step 7, before steps 8 and 9)

Every round, converged or not, rewrite `ledger.md`. If it does not exist, create it from the
`ledger-template` template, resolved with `specify preset resolve ledger-template` (installed at
`.specify/presets/ledger/templates/ledger-template.md`), replacing `[FEATURE NAME]` with the feature
name. Keep one row per inventory item, in the inventory's order:
`| ID | Result | Evidence | Checked at |`.

- **ID**: the item's stable reference, as in the coverage table (for example `FR-003`, `US1/AC2`,
  `SC-002`, `Constitution VII`, `plan: storage decision`).
- **Result**: `met`, `gap`, `needs spec decision`, `needs human verification` or `not assessed`.
  A row whose result is `confirmed by reviewer` or `deferred by reviewer` records a reviewer's
  `/confirm` or `/defer` from a pull request review: carry it forward unchanged unless the source
  it traces to changed, count `confirmed by reviewer` as `met` and `deferred by reviewer` as
  `needs human verification`, and never set either result yourself.
- **Evidence**: for `met` and `gap`, every file and test the result rests on, separated by `, `;
  otherwise the reason. Never a `|` inside a cell.
- **Checked at**: for a re-checked row, the assessed commit noted before step 4, not the commit
  that records this round (its SHA depends on this file, so it cannot be written into it); a
  carried row keeps its commit. The next round's diff from the assessed commit then also lists
  this round's own `tasks.md`, `learnings.md` and `ledger.md` changes; they are never evidence and
  trigger no re-check.

Drop rows of items no longer in the inventory.

After the table, keep a `## Human verification` section with one line per
`needs human verification` row, `- **<ID>**: `<command>``: the command the pull request review
recommends to the reviewer, ready to paste. Use `/confirm <what to check, how, and where to record
the result>` when a person can check it before merging, or `/defer <why and when it is checked>`
when it needs a later run (for example a release qualification run or a measurement in a
deployment). Keep an existing line while its row stays `needs human verification`.


## Spec learnings

> **This section adds to the steps below and supersedes them where it says so.** The core
> Operating Constraints say the only write is appending to `tasks.md`; this preset also allows
> creating and updating `FEATURE_DIR/learnings.md`. Every other constraint still applies: never
> modify `spec.md`, `plan.md`, existing tasks or application code.

`FEATURE_DIR/learnings.md` remembers what earlier convergence rounds decided and which questions
the spec leaves open, so converge does not rediscover them round after round. Before step 4, read
it if it exists (its **Settled themes** and **Open spec decisions**); if it does not exist, start
with none.

### Sources of intent

- A finding must trace to `spec.md`, `plan.md`, a contract, a constitution principle or a task
  outside the `Convergence` phases. Tasks in earlier `## Phase N: Convergence` sections are
  evidence of settled themes, not new intent: never derive a new obligation from their wording.
- Never cite `learnings.md` as a `source-ref`; it records decisions, it does not define work.

### Classify every finding (in step 4, before step 7)

- **Gap**: a source of intent states the behavior and the code lacks or contradicts it, at any
  severity. Gaps are the only **actionable findings** in step 7; each becomes a task.
- **Settled**: an entry under Settled themes covers it and the code still follows that entry's
  rule. Not actionable. If the code no longer follows the rule, it is a Gap.
- **Open decision**: it refines a quality word (for example immediately, bounded, recoverable,
  accessible, safe across restarts) or an edge case beyond what any source of intent states. Not
  actionable. It is **known** when an existing Open spec decision, once answered, would settle it
  too; otherwise it is **new**.

Add a `Class` column (Gap, Settled, Open decision (known) or Open decision (new)) to the
findings table in step 6, and count each class in the summary metrics.

### Sweep a rule, not an occurrence

Gaps often share one rule (for example "no private object keys in exported diagnostics") and
differ only in where the code breaks it. Before step 7, group the Gaps by the rule they break:

- When a Gap breaks the rule of an existing Settled theme, it belongs to that theme; do not start
  a new theme for another occurrence of the same rule.
- For each rule, search the whole code scope from step 3 for **every** occurrence that breaks it,
  not only the one you noticed: other files, other call paths, other channels of the same kind
  (for example logs, traces, metrics and exception messages for a diagnostics rule).
- Emit **one task per rule** that covers all occurrences: name the rule, list each occurrence
  with its file, and ask for one regression test per occurrence. Split a rule into several tasks
  only when one task would not fit one implement phase, and then split by area, listing each
  task's occurrences.
- If you cannot list the occurrences with confidence, say how to find them in the task (the
  search to run and the scope to cover) rather than naming only the first one.

### Update learnings.md (after step 7, before steps 8 and 9)

Only when this round has at least one Gap or one new Open decision:

1. If `learnings.md` does not exist, create it from the `learnings-template` template, resolved
   with `specify preset resolve learnings-template` (installed at
   `.specify/presets/learnings/templates/learnings-template.md`), replacing `[FEATURE NAME]` with
   the feature name and dropping the example comments.
2. For each task appended in step 7, add its ID to the Settled theme whose rule it applies, or
   add a theme with that rule, its sources and its task ID. Keep one theme per rule: when two
   themes turn out to state the same rule, keep the first and add the other's tasks and
   occurrences to it, without deleting the other entry's history (mark it "merged into <theme>").
   List each theme's known **Occurrences** (file or call path) so later rounds can tell a new
   occurrence from a regression.
3. Add each new Open decision as `### OD<n>: <title>` with its quality word, the requirement it
   relates to, the open question, the evidence and one recommended reviewer command,
   `- **Recommended**: `<command>``, which the pull request review shows ready to paste:
   - `/answer <answer>` when the code may stay as it is: the answer you recommend, in full;
   - `/task <change>` when code or tests must change to follow a source of intent; never a change
     to `spec.md` or another feature document;
   - `/issue <title>` when the answer changes what `spec.md` or a design document states: that
     belongs in a follow-up spec, because editing them now would make the spec stale.
   Never remove or rewrite existing entries; you may add a missing `- **Recommended**` line to an
   entry that has no `- **Answer**` yet.
4. Add one line to the Round log: date, the phase appended (or "no tasks"), and the counts of
   gaps, settled findings and new open decisions.

When the round has no Gap and no new Open decision, leave `learnings.md` unchanged (and
uncreated).

### Converged

The `converged` outcome in step 7 keeps its core meaning: no actionable finding, so no Gap. Open
decisions, new or known, are not actionable: the code follows the spec as written, and another
round cannot answer them. A round whose only findings are new Open decisions records them in
`learnings.md`, appends no tasks and reports converged; the open decisions reach the user when the
implementation is handed over for review.


## User Input

```text
$ARGUMENTS
```

You **MUST** consider the user input before proceeding (if not empty).

## Pre-Execution Checks

**Check for extension hooks (before convergence)**:

- Check if `.specify/extensions.yml` exists in the project root.
- If it exists, read it and look for entries under the `hooks.before_converge` key
- If the YAML cannot be parsed or is invalid, do not skip silently: tell the user that `.specify/extensions.yml` could not be read (include the parser error) and that no hooks were checked, including any mandatory (`optional: false`) hooks registered there, then continue normally
- Filter out hooks where `enabled` is explicitly `false`. Treat hooks without an `enabled` field as enabled by default.
- For each remaining hook, do **not** attempt to interpret or evaluate hook `condition` expressions:
  - If the hook has no `condition` field, or it is null/empty, treat the hook as executable
  - If the hook defines a non-empty `condition`, skip the hook and leave condition evaluation to the HookExecutor implementation
- When constructing command invocations from hook command names, replace dots (`.`) with hyphens (`-`). For example, `speckit.git.commit` → `/speckit-git-commit`.
- For each executable hook, output the following based on its `optional` flag:
  - **Optional hook** (`optional: true`):

    ```text
    ## Extension Hooks

    **Optional Pre-Hook**: {extension}
    Command: `/{command}`
    Description: {description}

    Prompt: {prompt}
    To execute: `/{command}`
    ```

  - **Mandatory hook** (`optional: false`):

    ```text
    ## Extension Hooks

    **Automatic Pre-Hook**: {extension}
    Executing: `/{command}`
    EXECUTE_COMMAND: {command}

    Wait for the result of the hook command before proceeding to the Goal.
    ```
    After emitting the block above you MUST actually invoke the hook and wait for it to finish before continuing. Run it the same way you would run the command yourself in this agent/session (the invocation may differ from the literal `{command}` id shown above, e.g. a skills-mode agent runs it as `/skill:speckit-...` or `$speckit-...`). Emitting the block alone does not run the hook.

- If no hooks are registered or `.specify/extensions.yml` does not exist, skip silently

## Goal

Close the gap between what a feature's specification, plan, and tasks call for and what the
codebase currently implements. Read `spec.md`, `plan.md`, and `tasks.md` as the **sole
source of intent** (with the constitution as governing constraints), assess the current
state of the code, determine which requirements, acceptance criteria, plan decisions, and
existing tasks are unmet, incomplete, or only partially satisfied, and **append each piece
of remaining work as a new, traceable task** at the bottom of `tasks.md` so that
`/speckit-implement` can complete it. This command MUST run only after
`/speckit-implement` has run on the current `tasks.md`, and after `/speckit-tasks` has produced a complete `tasks.md`.

This is **not** a diff tool and does **not** track changes. It assesses the present state
of the code relative to the feature's artifacts — no git, no branch comparison, no history.

## Operating Constraints

**APPEND-ONLY, NEVER REWRITE**: The command's **only** write is appending a new
`## Phase N: Convergence` section to `tasks.md`. It MUST NOT:

- modify `spec.md` or `plan.md` in any way;
- rewrite, renumber, reorder, or delete any existing task (including tasks from a prior
  Convergence phase);
- modify, create, or delete any application code — completing the appended tasks is the
  job of `/speckit-implement`.

When the codebase already satisfies everything, the command MUST leave `tasks.md`
**byte-for-byte unchanged** (no empty Convergence header) and report a clean result.

**Constitution Authority**: The project constitution (`.specify/memory/constitution.md`) is
**non-negotiable**. Code that violates a MUST principle is the highest-severity finding and
produces a corresponding remediation task. If the constitution is an unfilled template,
skip constitution checks gracefully rather than failing.

## Execution Steps

### 1. Initialize Convergence Context

Run `.specify/scripts/powershell/check-prerequisites.ps1 -Json -RequireSpec -RequireTasks -IncludeTasks` once from repo root and parse JSON for FEATURE_DIR and AVAILABLE_DOCS. Derive absolute paths:

- SPEC = FEATURE_DIR/spec.md
- PLAN = FEATURE_DIR/plan.md
- TASKS = FEATURE_DIR/tasks.md
- CONSTITUTION = `.specify/memory/constitution.md` (if present)
If `spec.md`, `plan.md`, or `tasks.md` is missing, STOP with a clear, actionable message naming the
prerequisite command to run (`/speckit-specify` for a missing spec, `/speckit-plan` for a missing plan,
`/speckit-tasks` for missing tasks). Do not produce partial output.
For single quotes in args like "I'm Groot", use escape syntax: e.g 'I'\''m Groot' (or double-quote if possible: "I'm Groot").

### 2. Load Artifacts (Progressive Disclosure)

Load only the minimal necessary context from each artifact:

**From spec.md:**

- Functional Requirements (FR-###)
- Success Criteria (SC-###) — include only items requiring buildable work; exclude
  post-launch outcome metrics and business KPIs
- User Stories and their Acceptance Scenarios
- Edge Cases (if present)

**From plan.md:**

- Architecture/stack choices and technical decisions
- Data Model references
- Phases and named touch-points (files/components the plan says will be created or edited)
- Technical constraints

**From tasks.md:**

- Task IDs (to compute the next ID and next phase number)
- Descriptions, phase grouping, and referenced file paths

**From constitution (if not an unfilled template):**

- Principle names and MUST/SHOULD normative statements

### 3. Build the Intent Inventory

Create an internal model (do not echo raw artifacts):

- **Requirements inventory**: one stable key per FR-### / SC-### / user-story acceptance
  scenario (e.g. `US1/AC2`), plus the plan decisions and constitution principles that
  impose buildable obligations.
- **Code-scope map**: from the file paths named in `plan.md` and `tasks.md`, plus a keyword
  search for the concepts each requirement describes, derive the set of source files and
  components in scope for assessment. Bound the assessment to these — do **not** infer
  scope beyond what the artifacts define.

### 4. Assess the Codebase and Classify Findings

Include every existing task in the intent inventory, regardless of checkbox state or
Convergence phase: completion claims are not evidence. Verify current behavior against
the spec, plan, tasks, and constitution; for corrective task chains, assess the resulting
behavior, not superseded implementation details. Check both unmet obligations and
implementation that contradicts, exceeds, or falls outside the stated intent.

For each item in the intent inventory, inspect the current code in scope and produce a
`Finding` only where there is a gap. Classify every finding by **gap type**:

- **`missing`**: the required work is absent from the code entirely.
- **`partial`**: the work exists but does not yet fully satisfy the requirement /
  acceptance criterion / plan decision.
- **`contradicts`**: the code does something that conflicts with stated intent or a
  constitution MUST principle.
- **`unrequested`**: the code contains work not called for by the spec, plan, or tasks
  (surfaced for awareness — converge does **not** delete code, it only appends a task to
  review/justify or remove it).

Each `Finding` records: a stable id, the `source-ref` it traces to, the `gap-type`, a
severity, and a short human-readable description with the evidence (the file/area observed).

**Edge cases:**

- **Little or no code yet**: treat the entire specified scope as `missing` remaining work
  rather than failing.
- **Nothing remains**: produce zero findings and follow the converged branch in Step 7.

### 5. Assign Severity

- **CRITICAL**: violates a constitution MUST principle, or a `missing`/`contradicts` gap
  that blocks baseline functionality of a P1 user story.
- **HIGH**: a `missing` or `partial` gap on a core functional requirement or acceptance
  criterion.
- **MEDIUM**: a `partial` gap on a secondary requirement, or an `unrequested` addition with
  unclear justification.
- **LOW**: minor partial gaps, polish, or low-risk `unrequested` additions.

### 6. Present the In-Session Findings Summary

Before appending anything, output a compact, severity-graded summary (no file writes yet):

## Convergence Findings

| ID | Gap Type | Severity | Source | Evidence | Remaining Work |
|----|----------|----------|--------|----------|----------------|
| F1 | missing  | HIGH     | FR-008 | Example: no append-only guard detected in path/to/module.py when writing tasks.md | Add append-only enforcement |

**Summary metrics:**

- Requirements / acceptance criteria checked
- Plan decisions checked
- Constitution principles checked (or "skipped — template")
- Findings by gap type (missing / partial / contradicts / unrequested)
- Findings by severity

### 7. Append Convergence Tasks (or report converged)

**If there are one or more actionable findings** (`tasks_appended` outcome):

Append to the **end** of `tasks.md`, per the append contract:

1. Scan all existing task IDs; let `M` be the maximum. Determine the next phase number `N`
   (highest existing phase + 1).
2. Write a single new section header `## Phase N: Convergence`.
3. Emit one checklist item per actionable finding, ordered CRITICAL/HIGH first, assigning
   zero-padded IDs `T{M+1:03d}, T{M+2:03d}, …`:

   ```markdown
   - [ ] T042 <imperative description> per <source-ref> (<gap-type>)
   ```

   `<source-ref>` traces the task to its origin: e.g. `FR-003`, `SC-002`,
   `US1/AC2`, `plan: storage decision`, `Constitution II`.

   `<gap-type>` is one of `missing`, `partial`, `contradicts`, `unrequested`.

   Constitution-violation tasks MUST be emitted first and described as
   `CRITICAL`.
4. Never reuse or renumber existing IDs. If a prior Convergence phase exists, add a new,
   separately-numbered one below it — do not touch the old one.

**If there are no actionable findings** (`converged` outcome):

- Do **not** modify `tasks.md` at all — no empty phase header.
- Report: **"✅ Converged — the implementation satisfies the spec, plan, and tasks."**
- Include the summary counts of what was checked.

### 8. Provide Next Actions (Handoff)

- On `tasks_appended`: state how many tasks were appended under which phase, and recommend
  running `/speckit-implement` to complete them; note that a follow-up converge
  run will find fewer or no remaining items.
- On `converged`: recommend proceeding to review / opening a PR. No further implement pass
  is needed for this feature's specified scope.

### 9. Check for extension hooks

After producing the result, check if `.specify/extensions.yml` exists in the project root.

- If it exists, read it and look for entries under the `hooks.after_converge` key
- If the YAML cannot be parsed or is invalid, do not skip silently: tell the user that `.specify/extensions.yml` could not be read (include the parser error) and that no hooks were checked, including any mandatory (`optional: false`) hooks registered there, then continue normally
- Filter out hooks where `enabled` is explicitly `false`. Treat hooks without an `enabled` field as enabled by default.
- For each remaining hook, do **not** attempt to interpret or evaluate hook `condition` expressions:
  - If the hook has no `condition` field, or it is null/empty, treat the hook as executable
  - If the hook defines a non-empty `condition`, skip the hook and leave condition evaluation to the HookExecutor implementation
- Report the convergence outcome (`converged` or `tasks_appended`) in-session before listing
  any hooks, so users can decide whether to run optional follow-up commands.
- When constructing command invocations from hook command names, replace dots (`.`) with hyphens (`-`). For example, `speckit.git.commit` → `/speckit-git-commit`.
- For each executable hook, output the following based on its `optional` flag:
  - **Optional hook** (`optional: true`):

    ```text
    ## Extension Hooks

    **Optional Hook**: {extension}
    Command: `/{command}`
    Description: {description}

    Prompt: {prompt}
    To execute: `/{command}`
    ```

  - **Mandatory hook** (`optional: false`):

    ```text
    ## Extension Hooks

    **Automatic Hook**: {extension}
    Executing: `/{command}`
    EXECUTE_COMMAND: {command}
    ```
    After emitting the block above you MUST actually invoke the hook and wait for it to finish before continuing. Run it the same way you would run the command yourself in this agent/session (the invocation may differ from the literal `{command}` id shown above, e.g. a skills-mode agent runs it as `/skill:speckit-...` or `$speckit-...`). Emitting the block alone does not run the hook.

- If no hooks are registered or `.specify/extensions.yml` does not exist, skip silently


## Learnings summary

End the report with one line: `Learnings: <gaps> gaps · <settled> settled · <new> new open
decisions · <known> known open decisions` and the path of `learnings.md` when it changed.
