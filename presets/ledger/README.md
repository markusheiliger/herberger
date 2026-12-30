# Coverage Ledger preset

Wraps `/speckit-converge` so each spec keeps a coverage ledger in `specs/<id>/ledger.md`. Without
it, every converge round judges every requirement of the spec from scratch: on a large spec, some
of those fresh verdicts on unchanged code differ from the last round, so rounds keep finding
something. With it, a round re-checks only what may have changed.

## What it changes

Before assessing, converge reads `ledger.md` and re-checks an inventory item only when:

| Condition | Why |
|---|---|
| It has no row yet | New to the inventory |
| Its result is `gap` or `not assessed` | Not settled yet |
| A file or test in its Evidence changed or is gone | Its code changed |
| Its source (spec, plan, a contract, the constitution) changed | Its intent changed |
| A changed file is no row's evidence | New code that may implement or break an item |

Every other row is carried forward with its result. After step 7, converge rewrites `ledger.md`
every round, converged or not: one row per item with `ID | Result | Evidence | Checked at`.
`Checked at` is the commit the round assessed (`HEAD` before it changed anything), not the commit
that records the round, whose SHA depends on the ledger itself.

The ledger is bookkeeping, not intent: it is never a source of requirements, and it is separate
from `learnings.md` (preset `learnings`), whose lessons the Learn workflow compiles into project
guidance.

## Order

Install it at priority 20, between `tuning` (10, outermost) and `learnings` (30): its section then
follows tuning's coverage rules and precedes the learnings classification.

## Install and update

The source lives here; the installed copy and the generated skill are committed, because the
GitHub workflows use them as checked out and never run `specify`.

```bash
specify preset add --dev presets/ledger --priority 20  # install
specify preset remove ledger                           # then add again after changing the source
```

Commit `presets/ledger/`, `.specify/presets/` and the generated skill
`.github/skills/speckit-converge/SKILL.md` together. Nothing reinstalls the preset automatically
when its source changes, so reinstall it by hand.

On GitHub, the implement workflow's converge step commits `ledger.md` together with `tasks.md` and
`learnings.md`, and the review step opens one review thread per `needs human verification` row on
the pull request, recommending the command converge wrote under `## Human verification`. A
reviewer who replies `/confirm <evidence>` or `/defer <reason>` and resolves the thread has the
Review workflow set the row to `confirmed by reviewer` or `deferred by reviewer`, with that text as
its evidence; converge carries such a row forward and never sets those results itself.
