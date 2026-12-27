---
strategy: wrap
---

## Assess for coverage

> **This section adds to everything below and supersedes it where it says so**, including any
> other section that wraps this command. A round finds every gap it can, not the first one.

1. **Breadth first (step 4).** Check every functional requirement, acceptance scenario, buildable
   success criterion and constitution MUST principle of the intent inventory once against the code
   before looking deeper anywhere. Confirming a gap does not end the assessment.
2. **Recent work last.** Tasks in the newest Convergence phases were just implemented with their
   own regression tests. Assess the areas they did not touch first, and return to their files only
   for inventory items still unassessed.
3. **Code over reproduction.** Judge each item by reading the code and running the existing test
   suites. Reproduce behavior in a browser or a live service only to settle a finding the code
   cannot decide, and at most once per round.
4. **Stated behavior only.** A finding is actionable only when a sentence of the spec, the plan, a
   contract or a constitution MUST principle states the behavior the code misses. A further edge
   case next to a recent convergence fix (another timing overlap, retry ordering or announcement
   variant) that no source states needs a spec decision: report it as such and append no task
   for it. CRITICAL is only for a constitution MUST violation or a gap that breaks baseline
   functionality of a P1 user story; citing a quality principle alone does not make a finding
   CRITICAL.
5. **Coverage table (step 6).** After the findings table, add `## Coverage` with one row per
   inventory item: `ID | Result | Evidence`, where Result is `met`, `gap`, `needs spec decision`
   or `not assessed`, and Evidence names the file, test or reason. Every `not assessed` row gives
   its reason. Add the count per result to the summary metrics; the size of the inventory alone
   is not coverage.
6. **Converged (step 7).** In addition to any other condition for the converged outcome in this
   command, it requires that no coverage row is `not assessed`. A round without actionable
   findings that still has `not assessed` rows leaves `tasks.md` unchanged and reports
   "Incomplete: <n> items not assessed" with their IDs instead of "✅ Converged".

{CORE_TEMPLATE}
