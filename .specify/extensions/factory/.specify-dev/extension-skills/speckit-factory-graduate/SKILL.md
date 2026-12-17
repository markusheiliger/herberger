---
name: speckit-factory-graduate
description: Drive the selected feature specification to ready-to-implement through
  Clarify, Plan, Tasks and Analyze.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:factory
  version: 0.0.0
---

# Factory Graduate Skill

# Graduate

Graduate the currently selected feature. A single Spec Kit workflow, bundled with this skill, does the
work: it repeats Clarify until no questions remain, then runs Plan → Tasks → Analyze and remediates
CRITICAL and HIGH findings from the earliest affected phase. Each loop is limited to 5 rounds. You start
that workflow, relay its questions to the user, resume the same run with the user's exact answers and
report the outcome. Never perform a phase yourself, and never create a feature, implement code, commit,
push or release.

## User Input

```text
$ARGUMENTS
```

The input is optional context, or the user's answer to a question from a paused graduation run.

## 1. Preflight

Stop before running anything if any check fails. Report what is missing or unsupported and how to fix
it. Never fall back to another workflow location.

1. **Integration**: read `.specify/integration.json`. Require `integration` to be `copilot` and
   `integration_settings.copilot.parsed_options.skills` to be `true`. Copilot merely being installed is
   not enough. Otherwise report that Graduate supports only the Copilot integration installed with
   skills (`specify integration install copilot --integration-options="--skills"`).
2. **Workflow resource**: the workflow is the file `workflows/graduate.yml` inside this skill's own
   folder, next to this `SKILL.md`. In a standard project that is
   `.github/skills/speckit-factory-graduate/workflows/graduate.yml`. Resolve its absolute
   path from this skill's location, not from the current working directory. Never use a copy under
   `.specify/`. If the file is missing, report that the extension must be reinstalled or the skill
   regenerated using the documented Factory install checks. The workflow's sibling `phase.py`
   must also exist.
3. **CLIs**: require `specify` on PATH, and Copilot CLI (`copilot --version`) because workflow steps
   run through it. Require `python3 --version` for the bundled phase launcher.
4. **Feature**: run `.specify/scripts/powershell/check-prerequisites.ps1 -Json -PathsOnly` (or
   `.specify/scripts/bash/check-prerequisites.sh --json --paths-only`) from the repository root. Use
   its `FEATURE_DIR`, made relative to the repository root, and require `FEATURE_DIR/spec.md` to
   exist. If no feature is selected, ask the user to select one with Spec Kit's normal mechanism.

## 2. Confirmations

1. Tell the user that every workflow step runs headless through Copilot CLI with automatic tool
   approval (`--yolo`), and may read and write files in this project. Explain that captured phase
   output and their answers persist in local run state under `.specify/workflows/runs/`, so they must
   not include secrets. Start only after their explicit consent.
2. If `plan.md` or `tasks.md` already exists in the feature directory, ask the user to confirm that
   Graduate may regenerate them. Remediation rounds in the same run may regenerate them again; this
   one confirmation covers that.
3. If the user declines either confirmation, stop without changes.

## 3. Start the run

From the repository root, run with empty, non-interactive standard input:

```text
specify workflow run "<absolute workflow path>" --input feature=<feature dir> --json
```

The result is one JSON object with `run_id`, `status` and, when paused, `gate`. Remember the
`run_id` and the feature directory. Then handle the status as described below.

## 4. Paused: relay a decision

A `paused` run is waiting at a decision gate. Read the gate from the run JSON, or from
`specify workflow status <run_id> --json` when you return to a run later:

- `gate.step_id` is the gate ID, for example `plan_verdict_2`. If `current_step_id` has the form
  `<loop>:<id>:<n>`, use `<id>`.
- The site is the gate ID without `_verdict_<n>` (`clarify`, `fix_spec`, `plan`, `tasks` or
  `analyze`). The answers input is `<site>_answers`.
- `gate.message` is the requesting phase's JSON request:
  `{"phase":"plan","outcome":"decision","questions":[{"id":"...","prompt":"...","choices":[...]}]}`.

If the message is not valid JSON with at least one question, each with a unique non-empty `id`
and a non-blank `prompt`, do not guess. Report the run ID and gate as blocked, and stop.

Present the phase, the round (`fix_spec` gates belong to a remediation round) and every question's
`prompt` and `choices` unchanged. Do not show the gate's `approve`/`reject` options; they are
control verdicts, not user choices. Collect exactly one answer per question ID: the exact selected
choice when choices exist, otherwise the user's text exactly as given. Do not trim, rephrase,
translate or default any answer. An explicit "no" or negative answer is a valid answer.

**Resume only when every question has a valid answer.** First run
`specify workflow status <run_id> --json` again. Confirm that the run is still `paused` at the same
gate and still belongs to the same feature. Make sure no other resume of this run is in progress.
Then resume once:

```text
specify workflow resume <run_id> --input <gate id>=approve --input <site>_answers=<payload> --json
```

`<payload>` is `{"gate":"<gate id>","answers":{"<question id>":"<answer>"}}` serialized as JSON and
passed as one argument value, quoted for the shell you use, never interpolated into shell code.
`approve` only releases the gate; it is never an answer. Never approve any other gate, reuse an earlier
verdict, or send `reject`.

**Cancelled, unanswered or invalid answers**: if the user cancels, declines to answer, gives an
answer outside the offered choices or leaves a question unanswered, send neither a verdict nor a
resume. The run stays paused at the same gate. Report the run ID and gate, and tell the user to
invoke Graduate again with their answers to continue. When invoked again with an answer, look up the
paused run with `specify workflow status <run_id> --json`. If you no longer know the run ID, run
`specify workflow status --json` and pick the paused `speckit-factory-graduate` run. Then recheck
and resume as above.

After each resume, handle the new status the same way. A run can pause several times; each pause
uses a new gate.

## 5. Completed: report readiness

A completed run is not, by itself, ready. Read the final outcomes from the run's persisted state
`.specify/workflows/runs/<run_id>/state.json`, under `step_results.<step id>.output.stdout`, which
holds each phase's JSON outcome:

1. If `step_results.clarify_limit` exists, the Clarify limit was reached: report **not ready
   (clarification)**. List the remaining questions from the latest `clarify_discover` outcome.
2. Otherwise take the effective Analyze outcome: when the `analyze` outcome is `decision`, use the
   `analyze_continue` outcome; otherwise use `analyze`. Never pick `analyze_continue` only because it
   exists, because it can be left over from an earlier round.
   - `critical` and `high` both 0: report **ready**.
   - Otherwise: report **not ready (findings)** after the remediation limit, and list every finding in
     `findings`.
3. If the outcome cannot be read or parsed, report readiness as **unknown**.

Also report the `medium` and `low` counts as non-blocking, the feature artifacts produced (`spec.md`,
`plan.md`, `tasks.md`), and the Analyze `report`.

After the workflow has completed successfully and you have established its final readiness
outcome, invoke `/speckit-factory-status` with the following explicit context, using the
resolved feature directory from preflight:

```text
Invocation mode: graduate-finalization
Command outcome: completed
Readiness outcome: <ready|not ready (findings)|not ready (clarification)|unknown>
Resolved feature directory: "<absolute path>"
```

Pass `ready` only for the final ready result; use the corresponding not-ready value for successful
not-ready outcomes, and use `unknown` when the completed run's result cannot be read or parsed. The
status command reads `tasks.md` itself before setting Ready. Do not invoke finalization
from an intermediate Analyze step or when the workflow failed or was aborted. Run it after workflow
completion, outside all captured native command outputs. Each captured native command response
must remain exactly one valid JSON object; do not append hook prose to or otherwise alter those
responses. Report the final status result with the Graduate outcome.

## 6. Failed or aborted: report the blocker

- **failed**: report the phase and loop round that failed, the run ID, the artifacts already
  completed, and the error from the run JSON or `specify workflow status <run_id> --json`. Readiness is
  **unknown**, never ready. Explain the corrective action:
  - `validate_analyze` / `analyze_invalid`: the Analyze outcome had missing, non-integer or
    inconsistent counts or route.
  - `*_rejected` or a `from_json` error: a phase returned missing, malformed, truncated, prose-only or
    wrongly tagged output, or a continuation requested a second decision.
  - `*_exhausted`: a decision pool was exhausted.
  - A failed command step: the Copilot CLI phase itself failed.

  After the blocker is fixed, the user can retry with `specify workflow resume <run_id>`, or invoke
  Graduate again to start a new run.
- **aborted**: the runner stopped the run. Report it as terminal, with the run ID and completed
  artifacts. A cancelled question is never an abort; it stays paused.

Never infer a question from prose output, assume there were no questions, or resume automatically
without the user's answers.
