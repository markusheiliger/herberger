---
applyTo: "**"
excludeAgent: "cloud-agent"
---

# Reviewing Spec Kit pull requests

A pull request from a `specs/<spec-id>` branch implements the spec in `specs/<spec-id>/`. Review it
against that spec, not only the diff:

- Before reviewing, read `specs/<spec-id>/spec.md` (user stories, acceptance scenarios, functional
  requirements, success criteria), `plan.md`, `data-model.md`, `contracts/` and `tasks.md` on the
  pull request branch, and `.specify/memory/constitution.md`.
- Flag code that contradicts a requirement, an acceptance scenario, a contract or a constitution
  principle, and requirements or done tasks that the code does not implement.
- Flag behavior the spec does not ask for.
- Flag missing tests where the constitution requires them.
- Name the requirement, scenario, contract or task ID that a comment is about, for example `FR-012`
  or `T143`.
- Put each finding in its own comment and start it with one sentence that says what to change; the
  first sentence becomes a task title.
- Skip formatting and naming nits that no linter or constitution rule asks for.
- Do not comment on files under `specs/`; they are the source of truth for this pull request.
