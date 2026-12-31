---
description: Perform a non-destructive cross-artifact consistency and quality analysis across spec.md, plan.md, and tasks.md after task generation, guided by the project's learnings.
strategy: wrap
---

## Project learnings

If `.specify/memory/learnings.md` exists (next to the constitution), read its `## Analyze`
section when you load the artifacts below. Each item is an if-then guidance the Learn workflow
compiled from earlier specs' convergence rounds: gaps that, unreported, later cost implementation
rounds. If the file does not exist, or the section is empty, skip this section.

- Add a detection pass: for each guidance whose **If** situation matches the artifacts, check
  whether they cover what its **then** part says, and report each miss as a finding in the
  category and with the severity the guidance gives (otherwise the category that fits and at least
  MEDIUM).
- Also apply the `## Clarify`, `## Plan` and `## Tasks` sections: report a matching situation the
  spec, plan or tasks do not address as a finding for the command that should have addressed it.
- Findings from guidance count toward the report's limits like any other; the analysis stays
  read-only. Never cite the learnings file as a source of requirements: the finding is that the
  artifacts leave the situation open.
- In the report's metrics, add `Learnings: <n> guidance(s) matched, <f> finding(s) from them`.

## Dependency order

Implementation runs tasks.md one phase at a time, in file order. Add a detection pass in the
Inconsistency category: for each task, check whether it needs a schema, migration, contract path,
service or behavior that only a task listed after it creates.

- A task that depends on a task in a later phase is a HIGH finding; recommend moving the
  prerequisite (or the part of it the earlier phase needs, as its own task) into the earliest
  phase that needs it.
- A task that depends on a task listed after it in the same phase is a HIGH finding too; recommend
  moving the prerequisite before it.
- Name both task IDs and what is needed in each finding.

{CORE_TEMPLATE}
