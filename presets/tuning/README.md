# Spec Kit Tuning preset

Tightens the prompts of Spec Kit's own commands without adding features. It wraps the core
commands only and works with or without other presets.

## Order

Install it with the lowest priority number of all presets (`--priority 10`; the project's presets
use steps of 10: `tuning` 10, `ledger` 20, `learnings` 30). Spec Kit composes a command from the core outwards, wrapping first
with the preset with the highest priority number, so this preset becomes the outermost layer: its
section comes first in the generated skill and supersedes every section below it, including other
presets'.

## What it changes

### `/speckit-converge`

Ends converge loops where every round confirms one gap in depth, usually next to the previous
round's fix, and stops:

| Rule | Effect |
|---|---|
| Breadth first | Every requirement, acceptance scenario, success criterion and MUST principle is checked once before looking deeper |
| Recent work last | Areas the newest Convergence phases did not touch are assessed first |
| Code over reproduction | Findings come from reading code and running existing tests; at most one live reproduction per round |
| Stated behavior only | An edge case no source states needs a spec decision and gets no task; CRITICAL only for MUST violations or broken P1 baselines |
| Coverage table | One row per inventory item: `met`, `gap`, `needs spec decision`, `needs human verification` or `not assessed` |
| Needs human verification | Rules the constitution verifies at merge or at release, and success criteria written as release acceptance checks, are not assessed per spec; any other item only a person, device or environment the runner lacks can judge gets no task and no open decision; it is listed for the reviewer |
| Design documents are inputs | Appended tasks change code, never a feature document; when the code follows `spec.md` but a design document disagrees, that design drift is one open spec decision per document, answered in the pull request review with `/answer`, or `/issue` for a follow-up spec that corrects the document, and appends no task |
| Converged | Also requires no `not assessed` row; otherwise the round reports "Incomplete" |

## Install and update

The source lives here; the installed copy and the generated skill are committed, because the
GitHub workflows use them as checked out and never run `specify`.

```bash
specify preset add --dev presets/tuning --priority 10  # install
specify preset remove tuning                           # then add again after changing the source
```

Commit `presets/tuning/`, `.specify/presets/` and the generated skill
`.github/skills/speckit-converge/SKILL.md` together. Nothing reinstalls the preset automatically
when its source changes, so reinstall it by hand.
