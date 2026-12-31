# Spec Learnings preset

Wraps `/speckit-converge` so each spec keeps its own learnings in `specs/<id>/learnings.md`, and
converge appends tasks only for substantiated gaps. It exists to end converge loops where every
round finds the next edge case of a requirement the spec never pins down.

It also wraps `/speckit-clarify`, `/speckit-plan`, `/speckit-tasks` and `/speckit-analyze` so they
apply the project's learnings in `.specify/memory/learnings.md`, next to the constitution, when
that file exists: what earlier specs' converge rounds had to add, turned into guidance that gets
the next spec complete before implementation starts.

## What it changes

Before the core converge steps, converge reads `learnings.md` (if present) and classifies every
finding:

| Class | Meaning | Effect |
|---|---|---|
| Gap | The spec, plan, a contract, the constitution or an original task states the behavior and the code lacks it, at any severity | A task, as before |
| Settled | A Settled theme covers it and the code still follows its rule | No task; a regression is a Gap |
| Open decision | It refines a quality word or edge case no source document states | No task; recorded when new |

Gaps that break the same rule are grouped: converge searches the whole scope for every
occurrence and appends one task per rule that lists them all, instead of one occurrence per round,
and keeps one Settled theme per rule. Tasks from earlier Convergence phases are evidence, not new
intent, and `learnings.md` is never a
source of requirements. Converge creates or updates `learnings.md` only when a round has a gap or
a new open decision, before the `after_converge` hooks run, and reports converged when a round has
no gap, as core converge does: open decisions do not keep the loop going, because no later round
can answer them.

## learnings.md

Three sections, from `templates/learnings-template.md`:

- **Settled themes**: the rule each appended task adopted, with its sources and task IDs.
- **Open spec decisions**: questions no source document answers, with the quality word, the
  requirement, the evidence and a recommended reviewer command. On GitHub, the implement workflow
  opens one review thread per unanswered decision before it marks the pull request ready for review,
  showing that command ready to paste; the pull request stays a draft until every decision is
  settled. The spec is not edited after handover, because that would
  make it stale: the reviewer replies `/answer <text>` (recorded under the decision as
  `- **Answer**: …`), `/task <change>` (a review task that changes code, never a spec document) or
  `/issue <title>` (a follow-up spec with a `## Supersedes` section), and resolves the thread; the
  Review workflow applies it when the review is submitted.
- **Round log**: one line per round that changed the file.

## Project learnings

`.specify/memory/learnings.md` is compiled by the Learn workflow (`.github/workflows/learn.yml`)
whenever a `specs/*/learnings.md` reaches `main`, from `templates/project-learnings-template.md`.
It has one section per command, `## Clarify`, `## Plan`, `## Tasks` and `## Analyze`, of
guidance in the form `- **If** <situation>, **then** <what the command does>`, without references
to specs, tasks, requirements or phases. Each wrapped command reads its section before its core
steps and applies the guidance whose situation matches the spec at hand:

| Command | Effect of a matching guidance |
|---|---|
| `/speckit-clarify` | Asks its question as a high-impact ambiguity, within the usual question limit; only the user's answer changes the spec |
| `/speckit-plan` | Records the decision in the plan, research, data model or contracts, or lists it as an open question when it needs a product decision |
| `/speckit-tasks` | Generates its tasks for every occurrence it names, as long as a source document states the behavior |
| `/speckit-analyze` | Reports what the artifacts leave open, as an extra detection pass over all four sections |

The file is never a source of requirements. Without it, the four commands behave as without the
preset. Edit it by hand only when no Learn run is in progress; a run whose base it changed refuses
to publish, and the next run compiles again on top of the edit.

## Dependency order

Implementation on GitHub runs `tasks.md` one phase at a time. Independent of the project learnings,
`/speckit-tasks` orders tasks so that none depends on a task in a later phase (a shared schema,
contract path or service goes into the earliest phase that needs it) and, within a phase, lists
each task after the tasks it needs. `/speckit-analyze` reports a task that depends on a later phase
as HIGH and one that depends on a later task of its own phase as MEDIUM, naming both tasks.

## Install and update

The source lives here; the installed copy and the generated skill are committed, because the
GitHub workflows use them as checked out and never run `specify`.

```bash
specify preset add --dev presets/learnings --priority 30   # install (innermost, after tuning and ledger)
specify preset remove learnings               # then add again after changing the source
```

Commit `presets/learnings/`, `.specify/presets/` and the generated skills
`.github/skills/speckit-{converge,clarify,plan,tasks,analyze}/SKILL.md`
together. Unlike the extensions, nothing reinstalls the preset automatically when its source
changes, so reinstall it by hand. Remove it with `specify preset remove learnings`.

On GitHub, the implement workflow's converge step commits `tasks.md` and `learnings.md`; its
publish check allows a converge round to change nothing else (`tasks.md` only by appending).
