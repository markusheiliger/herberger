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

## Dependency order

Implementation runs one phase at a time, in file order, and stops when a task needs work that a
later phase does. Order tasks so that never happens:

- No task depends on a task in a later phase. When a story needs a schema, migration, contract path,
  service or behavior that a later story also uses, create it in the earliest phase that needs it
  (Foundational when several stories need it), and let the later task extend it.
- Within a phase, list a task after the tasks it depends on. In particular, a contract or OpenAPI
  change comes before the contract tests that validate against it, and a migration before the tests
  and code that use its tables.
- Before writing tasks.md, check each task against every task listed after it; move what it needs
  earlier.

{CORE_TEMPLATE}
