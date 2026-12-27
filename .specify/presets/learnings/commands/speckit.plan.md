---
description: Execute the implementation planning workflow using the plan template to generate design artifacts, guided by the project's learnings.
strategy: wrap
---

## Project learnings

If `.specify/memory/learnings.md` exists (next to the constitution), read its `## Plan` section
when you load the context below. Each item is an if-then guidance the Learn workflow compiled from
earlier specs' convergence rounds: design decisions that, left unrecorded, later cost
implementation rounds. If the file does not exist, or the section is empty, skip this section.

- For each guidance whose **If** situation matches this feature, record what its **then** part
  asks for in the plan, `research.md`, `data-model.md` or the contracts, wherever it belongs, as a
  decision of this feature with its rationale.
- A guidance shapes the design; it does not add requirements. When following it needs a product
  decision the spec does not make, list it under the plan's open questions or as a
  NEEDS CLARIFICATION item instead of deciding it.
- Never cite the learnings file in the artifacts; state the decision in this feature's own terms.
- In the completion report, add one line: `Learnings: <n> guidance(s) matched and applied`.

{CORE_TEMPLATE}
