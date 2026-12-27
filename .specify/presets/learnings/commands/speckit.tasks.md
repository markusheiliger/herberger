---
description: Generate an actionable, dependency-ordered tasks.md for the feature based on available design artifacts, guided by the project's learnings.
strategy: wrap
---

## Project learnings

If `.specify/memory/learnings.md` exists (next to the constitution), read its `## Tasks` section
when you load the design documents below. Each item is an if-then guidance the Learn workflow
compiled from earlier specs' convergence rounds: tasks that, left out, later came back as
convergence tasks. If the file does not exist, or the section is empty, skip this section.

- For each guidance whose **If** situation matches the spec or the design documents, generate the
  tasks its **then** part asks for, in the phase and user story they belong to, following the task
  format and organization rules below. Cover every occurrence, channel or call path the guidance
  names that this feature has, not only the first.
- A guidance never adds scope: a task must still trace to the spec, the plan, a contract or the
  constitution. When a guidance matches but no source document states the behavior, generate no
  task and report it as a gap for `/speckit-clarify` or `/speckit-plan` instead.
- Never cite the learnings file in a task.
- In the completion report, add one line: `Learnings: <n> guidance(s) matched, <t> task(s) from them`.

{CORE_TEMPLATE}
