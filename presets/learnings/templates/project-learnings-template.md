# Project learnings

Compiled by the Learn workflow from the specs' `learnings.md` files, which `/speckit-converge`
keeps. Each guidance is an if-then rule for `/speckit-clarify`, `/speckit-plan`, `/speckit-tasks`
or `/speckit-analyze` that would have caught a gap before implementation. The commands apply a
guidance only when its situation matches the spec at hand. This file is never a source of
requirements: it says what to ask, record, plan or check, not what a feature must do.

## Clarify

<!-- Example:
- **If** a requirement says the UI updates "immediately" or "live", **then** ask for the maximum
  delay the user may see and what the UI shows while an update is pending.
-->

## Plan

<!-- Example:
- **If** a feature exports diagnostics, logs, traces or metrics, **then** record in the plan which
  fields each channel may contain and which object keys or personal data it must never contain.
-->

## Tasks

<!-- Example:
- **If** the plan states a rule that applies to several channels or call paths, **then** generate
  one task per rule that lists every channel or call path it covers, with one regression test each.
-->

## Analyze

<!-- Example:
- **If** a requirement uses a quality word (bounded, recoverable, accessible, safe across
  restarts) without a measurable criterion, **then** report it as HIGH under Ambiguity.
-->
