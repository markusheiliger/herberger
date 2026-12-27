You maintain the project's learnings in `{{target}}`, next to the constitution. Spec Kit's
`/speckit-clarify`, `/speckit-plan`, `/speckit-tasks` and `/speckit-analyze` read it (through the
`learnings` preset) so that specs and their artifacts are complete before implementation starts and
`/speckit-converge` needs fewer rounds to find the gaps.

## Your input

Each spec's `learnings.md` was written by `/speckit-converge` while that spec was implemented:

- **Settled themes**: a rule the implementation missed and a converge round had to add tasks for,
  with its sources and the places the code broke it. Each one is work that clarify, plan, tasks or
  analyze could have caught before implementation.
- **Open spec decisions**: a quality word (for example immediately, bounded, recoverable,
  accessible) or edge case the spec never pinned down. Each one is a question clarify should have
  asked.
- **Round log**: how many rounds and gaps the spec needed; many rounds on one theme mean the
  guidance for it matters most.

These spec learnings are new or changed since the last compilation:

{{sources}}

## What to write

Update `{{target}}` (create it from `{{template}}` when it does not exist) so it holds the
project's guidance, folded from the input above into what is already there. Keep its structure:
the title, the `<!-- learned-through: ... -->` marker when present (do not change it), the
introduction, and exactly these sections in this order: `## Clarify`, `## Plan`, `## Tasks`,
`## Analyze`. Under each section, optional `### <topic>` headings group the guidance.

Every guidance is one list item of the form

`- **If** <a situation the command can recognize in a spec or its artifacts>, **then** <what the command does>.`

- Write the situation in general terms of the kind of feature, requirement or design (for example
  "a requirement exports diagnostics, logs or traces", "a list updates live while the user works in
  it"), never of a particular spec. The guidance must make sense in a project that never saw the
  spec it came from.
- **No spec references**: no spec IDs, names or paths, no task, requirement, success-criterion or
  decision IDs (T012, FR-003, SC-002, OD1), no phase numbers and no feature names. Do not cite
  where a guidance came from.
- Put each guidance under the command that would have prevented the gap:
  - **Clarify**: the question to ask, and the answer options worth offering, when a spec uses an
    undefined quality word or leaves an edge case open.
  - **Plan**: the design decision, contract detail or research the plan must record.
  - **Tasks**: the task to generate, the occurrences or channels it must cover, and the regression
    test to ask for.
  - **Analyze**: the gap to report, and its severity, when the artifacts miss the above.
  One lesson may become guidance for more than one command when each adds something.
- Generalize and merge. When a new lesson is a case of an existing guidance, sharpen that guidance
  instead of adding another; when two guidances say the same, keep one. Keep guidance that the
  input does not contradict; rewrite guidance the input shows to be wrong or too narrow. Prefer
  fewer, stronger guidances: at most about 15 per section.
- Leave out lessons that only apply to one spec's domain and would never recur, and lessons that
  merely restate what the command already does.

## Rules

- Change only `{{target}}`. Do not create, change or delete any other file, and do not commit.
- Read whatever helps, for example the constitution and the specs' `spec.md`, `plan.md` and
  `tasks.md`, to understand a lesson; the guidance still must not reference them.
- When the input teaches nothing new, leave `{{target}}` unchanged.

When you are done, write `{{result}}` as JSON: `{"outcome": "updated", "reason": "<one or two
sentences on what changed>"}`, or `{"outcome": "unchanged", "reason": "<why nothing changed>"}`.
