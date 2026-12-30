---
description: Assess the codebase against the feature's spec, plan and tasks, append tasks only for substantiated gaps, and keep spec-scoped learnings in learnings.md.
strategy: wrap
---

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

{CORE_TEMPLATE}

## Learnings summary

End the report with one line: `Learnings: <gaps> gaps · <settled> settled · <new> new open
decisions · <known> known open decisions` and the path of `learnings.md` when it changed.
