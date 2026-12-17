# Spec Kit Factory extension

This directory is the installable Spec Kit extension. Add commands under `commands/` and register them in `extension.yml`.

Install this directory during development after confirming the project has no existing Factory
installation or conflicts at the three generated skill names (Graduate, Timestamp, and Status):

```sh
specify extension add --dev /absolute/path/to/speckit-factory/src/factory
```

See the [repository README](https://github.com/markusheiliger/speckit-factory#install-in-a-spec-kit-project)
for release installation and upgrade checks.

## Replace an old dev install

Only the legacy `speckit-factory` **`--dev`** copy needs this one-time reinstall. It is not a
release upgrade. Before removing it:

1. Check all three names in Copilot's skill list and check for files or folders at
   `.github/skills/speckit-factory-graduate`, `.github/skills/speckit-factory-timestamp`, and
   `.github/skills/speckit-factory-status`.
   Also check that `factory` is not already registered and has no leftovers under
   `.specify/extensions/factory/` or in `.specify/extensions.yml`. If either name is occupied
   or the add would replace existing content, stop before running remove or add. Identify
   the conflict and resolve it with its owner; do not overwrite or delete it.
2. Check the old generated skill directories and the old extension files and configuration.
   Compare them with a clean copy of the old dev installation. If removal would delete any
   user-added file, edit or custom configuration, or you cannot verify that removal is safe,
   stop and leave the old copy and its hook intact.
3. If both checks pass, remove the old copy and verify that the old ID and generated entries
   are gone before adding the new source:

   ```sh
   specify extension remove speckit-factory
   specify extension list --json
   # Continue only after verifying removal.
   specify extension add --dev /absolute/path/to/speckit-factory/src/factory
   specify extension list --json
   ```

Verify the `factory` ID, all three generated skills, Graduate's bundled workflow, the
`before_specify` hook for `speckit.factory.timestamp`, and all nine Status hooks. Confirm no
old Factory entries, duplicate hooks or changes to unrelated content. A native add can skip a
skill and still report success; if any output is missing, stop and investigate before retrying.

Update saved references; the old names are not aliases:

| Old invocation | Replacement |
|---|---|
| `/speckit-speckit-factory-graduate` | `/speckit-factory-graduate` |
| `/speckit-speckit-factory-timestamp` | `/speckit-factory-timestamp` |

## Graduate

`/speckit-factory-graduate` drives the selected feature's existing `spec.md` to a ready-to-implement state.

**Requirements**

- Spec Kit 1.4.8 or later.
- The Copilot integration installed with skills (`specify integration install copilot --integration-options="--skills"`). Other integrations and the Copilot commands layout are not supported, and Graduate stops before running anything.
- Copilot CLI (`copilot`, or native `copilot.exe` on Windows) and Python 3 (`python3` on
  PATH), because the bundled phase launcher runs Copilot headlessly and validates its output.

**How it runs**

- The workflow `workflows/graduate.yml` is copied into the generated skill folder and run from there with `specify workflow run <path>`. It is never installed in `.specify/workflows/`.
- The phase launcher invokes the native skills with Copilot CLI JSONL output and reads the
  terminal assistant response, not the last JSON-looking substring of a text transcript.
  Earlier progress and hook messages are kept separate from the phase outcome. Spec Kit
  v1.4.8 [disables structured output for captured command steps](https://github.com/github/spec-kit/blob/v1.4.8/src/specify_cli/workflows/step/command/__init__.py#L356-L361);
  Graduate uses the bundled launcher rather than that text capture path.
  The launcher preserves Spec Kit's tool-approval opt-out and selects JSONL itself;
  it does not apply `SPECKIT_INTEGRATION_COPILOT_EXTRA_ARGS` to these phase calls.
- Graduate asks for consent first, because steps run headless with automatic tool approval. If `plan.md` or `tasks.md` already exists, it also asks before regenerating them.
- **Clarify loop**: Clarify repeats until it finds no questions, for at most 5 answered rounds plus a final check. If questions still remain after that, the run ends as not ready (clarification).
- **Remediation loop**: Plan, Tasks and Analyze run once. While Analyze reports CRITICAL or HIGH findings, a remediation round restarts at the earliest affected artifact: a Clarify fix round for the specification, Plan for the plan, or Tasks for the task list, followed by the remaining phases and Analyze. At most 5 remediation rounds run. MEDIUM and LOW findings are reported but do not block.

**Decisions**

Each phase returns one JSON outcome. When a phase needs a user decision, the run pauses at an unused gate, Graduate shows the phase's questions and choices unchanged, and resumes the same run with the user's exact answers. Cancelling or leaving a question unanswered leaves the run paused at the same gate; invoke Graduate again with the answers to continue.

**Failures**

Missing, malformed, prose-only or inconsistent phase output, including invalid Analyze counts or routes, fails the run before any dependent phase. Graduate reports the phase, round, run ID and corrective action.

**Readiness**

Graduate reports one of:

- **ready**: the final Analyze reports no CRITICAL or HIGH findings;
- **not ready (findings)**: findings remain after the remediation limit;
- **not ready (clarification)**: questions remain after the Clarify limit;
- **unknown**: the run failed or did not finish.

**Privacy**

Captured phase output and answers persist in local run state under `.specify/workflows/runs/`. Do not enter secrets as answers.

## Spec status lifecycle

The Factory extension maintains the existing `**Status**` field in each feature's `spec.md`.
Install the published Factory package using the [repository installation guide](https://github.com/markusheiliger/speckit-factory#install-in-a-spec-kit-project), or use the development install above; verify the `factory` extension and its registered commands and hooks with `specify extension list --json`. The same extension provides status lifecycle behavior in consumer projects; it is not a separate preset and does not modify Spec Kit core.

| Successful event | Status decision |
|---|---|
| Specify, Clarify, Plan, or Tasks | Draft |
| Standalone Analyze: no critical findings and `tasks.md` has open tasks | Ready |
| Analyze inside Graduate: high or critical findings | Draft; clean intermediate analysis does not promote |
| Graduate final result: ready with open tasks | Ready, after the workflow completes |
| Graduate final result: not ready | Draft |
| Implement: every task is checked | Completed |
| Converge: report confirms tasks were appended | Ready |

All seven lifecycle hooks and Graduate finalization use `/speckit-factory-status`.
[Spec Kit v1.4.8 surfaces hooks for the agent to execute](https://github.com/github/spec-kit/blob/v1.4.8/docs/extensions/api.md#L743-L755);
Factory gets the outcome from that agent's current context. The hook reports `updated`,
`already_matching`, or `skipped` with a reason. If an agent omits a mandatory hook, Status can
remain stale even when the native command succeeds. Verify the hook result rather than assuming
the field advanced. Graduate applies its final status only after the completed workflow; its
captured native command responses must remain single JSON objects.

Run `/speckit-factory-status` without arguments to report `plan.md` and `tasks.md` separately as
`fresh`, `stale`, `missing`, or `unknown`. A status-only edit leaves each result unchanged and
does not touch either file. A substantive spec edit still invalidates verified artifacts, even
when the Status value changes in the same edit.

The Plan and Tasks pre-hooks open an evidence attempt; the after-hook records a local baseline
under `.specify/factory/freshness/` only if the agent used the measured inputs and confirmed the
matching final save. Unverified generation does not block authoring or a valid status transition.
Pre-existing artifacts without matching evidence report `unknown` with a reason; the report
does not infer freshness from timestamps, write files, or regenerate anything.

The four former skills (`/speckit-factory-status-draft`, `/speckit-factory-status-analyze`,
`/speckit-factory-status-implement`, and `/speckit-factory-status-converge`) are removed without
aliases. Use `/speckit-factory-status` for reports and the normal native commands for lifecycle
updates. Custom callers should pass the actual command context to `speckit.factory.status`, not
a requested target value. Use the repository upgrade guide to refresh an existing installation.

## Timestamp

In Copilot's skills layout, invoke `/speckit-factory-timestamp` directly. Native `/speckit-specify`
also runs it automatically through the mandatory `before_specify` hook
(`speckit.factory.timestamp`). In projects whose `.specify/init-options.json` selects timestamp
numbering, it uses UTC for the spec directory's `YYYYMMDD-HHMMSS` prefix. The format is unchanged.

**When it acts**

- It supplies `SPECIFY_FEATURE_DIRECTORY` only when the effective numbering mode is timestamp and no directory was provided explicitly.
- Explicit directories, sequential numbering and projects without a numbering setting are left to native Spec Kit.
- It never creates the spec directory or files, writes `.specify/feature.json`, or touches branches. Branch names created by other hooks (such as the git extension) keep their own timestamps.

**How it builds the directory**

The bundled helper `scripts/timestamp.py` reports the UTC timestamp, the numbering settings and the file that currently supplies `speckit.specify`. It finds that file with `specify artifact info speckit.specify`, which reflects presets and overrides, and falls back to the default integration's manifest under `.specify/integrations/`. The hook then follows that file's own rules for the directory name and only replaces the timestamp. It never copies those rules.

**Requirements**

- Spec Kit 1.4.8 or later, with the `specify` CLI on `PATH`.
- A Python 3 interpreter available to the agent's shell. Spec Kit fixes the interpreter when the extension is installed: the project's `.venv`, then `python3` or `python` on `PATH`, otherwise the interpreter running Spec Kit.

**Failures**

If the project uses timestamp numbering but the specify skill file cannot be found, the hook reports `TIMESTAMP_OUTCOME=error` with the reason and supplies no directory, rather than guessing or falling back to local time.
