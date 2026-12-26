# Spec Learnings preset

Wraps `/speckit-converge` so each spec keeps its own learnings in `specs/<id>/learnings.md`, and
converge appends tasks only for substantiated gaps. It exists to end converge loops where every
round finds the next edge case of a requirement the spec never pins down.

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
a new open decision, before the `after_converge` hooks run, and reports converged only when a
round has neither.

## learnings.md

Three sections, from `templates/learnings-template.md`:

- **Settled themes**: the rule each appended task adopted, with its sources and task IDs.
- **Open spec decisions**: questions no source document answers, with the quality word, the
  requirement and the evidence. Answer them with `/speckit-clarify`.
- **Round log**: one line per round that changed the file.

## Install and update

The source lives here; the installed copy and the generated skill are committed, because the
GitHub workflows use them as checked out and never run `specify`.

```bash
specify preset add --dev presets/learnings    # install
specify preset remove learnings               # then add again after changing the source
```

Commit `presets/learnings/`, `.specify/presets/` and `.github/skills/speckit-converge/SKILL.md`
together. Unlike the extensions, nothing reinstalls the preset automatically when its source
changes, so reinstall it by hand. Remove it with `specify preset remove learnings`.

On GitHub, the implement workflow's converge step commits `tasks.md` and `learnings.md`; its
publish check allows a converge round to change nothing else (`tasks.md` only by appending).
