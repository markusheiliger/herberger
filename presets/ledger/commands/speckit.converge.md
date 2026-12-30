---
strategy: wrap
---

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

{CORE_TEMPLATE}
