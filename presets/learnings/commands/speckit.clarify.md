---
description: Identify underspecified areas in the current feature spec by asking up to 5 highly targeted clarification questions and encoding answers back into the spec, guided by the project's learnings.
strategy: wrap
---

## Project learnings

If `.specify/memory/learnings.md` exists (next to the constitution), read its `## Clarify` section
before the ambiguity scan below. Each item is an if-then guidance the Learn workflow compiled from
earlier specs' convergence rounds: questions that, left unasked, later cost implementation rounds.
If the file does not exist, or the section is empty, skip this section.

- For each guidance whose **If** situation matches this spec, treat the gap it names as an
  ambiguity in the scan, with high impact, unless the spec already answers it.
- Ask it the way the **then** part says, with its answer options when it gives them. The limit of
  questions per session, the one-question-at-a-time flow and the rules for encoding answers below
  still apply; when guidances leave more candidates than the limit, prefer those that cover the
  most requirements.
- A guidance is a reason to ask, never an answer: only the user's answer changes the spec. Never
  write a guidance into the spec without asking, and never mention the learnings file in it.
- In the completion report, add one line: `Learnings: <n> guidance(s) matched, <m> asked`.

{CORE_TEMPLATE}
