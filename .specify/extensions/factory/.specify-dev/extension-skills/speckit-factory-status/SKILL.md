---
name: speckit-factory-status
description: Apply Factory lifecycle status or report artifact freshness for the selected
  feature.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:factory
  version: 0.0.0
---

# Factory Status Skill

# Factory Status

Use the actual invocation context to distinguish a native hook or Graduate finalization from a
direct user request. Do not infer a hook or accept a target Status from free-text arguments.
Run `python3 .specify/extensions/factory/scripts/status.py <mode>` from the project root and send one UTF-8 JSON object on standard input
(use JSON escapes for shell-sensitive characters and paths). The helper prints one JSON object.

## Bare invocation: report freshness

Resolve the selected feature without persisting it. Use the installed native
`.specify/scripts/powershell/check-prerequisites.ps1 -Json -PathsOnly` or
`.specify/scripts/bash/check-prerequisites.sh --json --paths-only` for this project. If resolution
fails or does not yield an absolute `FEATURE_DIR`, report the reason and do not guess a feature.
Pass `{"feature_dir":"<FEATURE_DIR>"}` to `report`. Show a line each for `plan.md` and `tasks.md`
with its state (`fresh`, `stale`, `missing`, or `unknown`), any changed input IDs and any reason.
Do not refresh evidence, modify files, or gate a native operation.

## Before native Plan or Tasks: start a generation attempt

Invoke `begin` with `{"operation":"plan"}` or `{"operation":"tasks"}` from the matching pre-hook,
before native setup. Keep the returned `attempt_id` in this invocation. This neither resolves
the feature nor writes anything. Bring these steps back into the same native command:

1. Run native setup as usual. Bind the attempt to the resulting absolute `FEATURE_DIR`: pass
   `operation`, `attempt_id`, and `feature_dir` to `read` for the native tracked context loads.
   Use the returned `buffers` and measured optional input availability for generation, including
   inputs passed to delegates. Retain `feature_key` and `consumed_inputs`. Don't reopen tracked
   inputs for generation or mix in information from a conflicting setup availability list.
2. Before the final ordinary native save, pass `operation`, `attempt_id`, `feature_dir`,
   `feature_key`, and the complete intended UTF-8 text as `content` to `measure`. Retain its
   `expected_output_sha256` and `output_path`. Save that same buffer at that path using the
   normal authoring tool. After a successful write, retain `save_confirmation` with `attempt_id`,
   `output_path`, and `output_sha256` (the measured digest of the submitted buffer). Build
   confirmation only from the actual current final write call and its successful result.
3. Give the matching after-hook the active `attempt_id` and a `receipt` object with
   `attempt_id`, `feature_key`, `operation`, `consumed_inputs`, `expected_output_sha256`, and
   `save_confirmation`. A template seed or a digest obtained from disk after saving cannot
   establish what was saved. If any measured context was missing, truncated, or bypassed,
   report the reason and omit the receipt; continue normal native authoring without blocking.
   Never write again to obtain evidence. A Graduate continuation starts a new attempt.

## After a native command or Graduate

Only act if the current command context confirms a successful outcome and identifies the
resolved feature directory with its existing `spec.md`. Failed, cancelled, or ambiguous
commands are no-ops; report the diagnostic and do not guess. Call `lifecycle` with `event`,
`outcome: "completed"`, and `feature_dir`.

Use `after_specify`, `after_clarify`, `after_plan`, or `after_tasks` for successful authoring
to request Draft. With `after_plan` or `after_tasks`, include `attempt_id` and the complete
`receipt` when available. Evidence publication is independent of the Status update.

| Caller | Event and additional verified inputs |
|---|---|
| Standalone Analyze | `after_analyze`, `analysis_mode: "standalone"`, and integer `critical` from the current report. High findings alone do not block Ready if tasks remain open. |
| Intermediate Graduate Analyze | `after_analyze`, `analysis_mode: "graduate-intermediate"`, with integer `critical` and `high` counts. Do not infer the final result from this phase. |
| Completed Graduate workflow | `graduate-finalization` and its explicit `readiness` (`ready`, `not ready (findings)`, `not ready (clarification)`, or `unknown`). Confirm the full caller context against the completed run. |
| Implement | `after_implement`; the helper checks the feature's actual task list before setting Completed. |
| Converge | `after_converge`, and boolean `tasks_appended` when the current report confirms whether it appended work. No append or unclear results leave Status unchanged. |

The Graduate launcher supplies `FACTORY_GRADUATE_PHASE` to its child process. In Analyze,
use `graduate-intermediate` for the after-hook, even when the report has no blocking findings.
Do not set or clear the launcher context. The helper rejects mismatched Analyze mode and
rejects finalization from any Graduate phase.

Report the helper result (`updated`, `already_matching`, `skipped`, or `error`) and any evidence
diagnostic. Do not retry or edit the spec directly. Keep the lifecycle and evidence results out
of Graduate's captured phase stdout so each phase still returns exactly one valid JSON object.
