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
   inventory item: `ID | Result | Evidence`, where Result is `met`, `gap`, `needs spec decision`,
   `needs human verification` or `not assessed`, and Evidence names the file, test or reason. Every
   `not assessed` row gives its reason. Add the count per result to the summary metrics; the size
   of the inventory alone is not coverage.
6. **Needs human verification.** When the constitution assigns its rules to verification levels,
   assess only the levels it says a single spec covers (for example CI and Documents): leave
   rules verified at merge or at release out of the inventory, and leave out a success criterion
   the spec writes as a release acceptance check, keeping only any automated part it states. An
   item that remains and that the code and the existing tests cannot decide on this machine,
   because judging it needs a person, a device or an environment the runner lacks, is
   `needs human verification`, with that reason. It is neither a gap nor a spec decision: it
   appends no task, records no open decision and is assessed. It is listed for the reviewer
   instead.
7. **Design documents are inputs.** A task you append changes code, tests or build configuration
   so the code meets its sources; it never edits a document of the feature folder (`spec.md`,
   `plan.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`), not even to record
   what the code does. Implementation only reads them and rejects such tasks. When the code and a
   design document disagree:
   - **Gap**: the document states behavior the code misses, and neither `spec.md`, a constitution
     principle nor an earlier task deliberately settled it otherwise. Append a task that changes
     the code.
   - **Design drift**: the code follows `spec.md` and the constitution, and the document
     contradicts them, is outdated, or describes a choice an earlier task deliberately replaced
     (for example a renamed field, another library or a changed status code). It is not a gap and
     appends no task. In the coverage table a requirement the code meets stays `met`; an inventory
     item taken from the drifting document itself is `needs spec decision`. Record it as one open
     spec decision per document, `Design drift: <document>`, listing each section and what the
     code does instead. Its recommended command never edits the document, which would make the
     spec stale: `/answer <why the code is right and the document's wording can stand>` when the
     difference is harmless, `/issue <title>` for a follow-up spec that corrects the document
     when readers would be misled, or `/task <code change>` when the document is right after all.
     A known drift decision is not recorded again.
8. **Converged (step 7).** In addition to any other condition for the converged outcome in this
   command, it requires that no coverage row is `not assessed`. A round without actionable
   findings that still has `not assessed` rows leaves `tasks.md` unchanged and reports
   "Incomplete: <n> items not assessed" with their IDs instead of "✅ Converged".

{CORE_TEMPLATE}
