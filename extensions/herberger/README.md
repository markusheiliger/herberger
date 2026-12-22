# Herberger Spec Kit extension

From an initialized Spec Kit project, install this directory with
`specify extension add --dev "<absolute path to extensions/herberger>"`.
Requires Spec Kit 1.4.8 or later, Python 3, and the `gh` CLI for dispatch.

The `speckit.herberger.timestamp` command runs automatically before Specify.
It uses UTC for timestamp-numbered spec directories and leaves explicit paths
and sequential numbering alone. Specify still creates the directory and files.

The `speckit.herberger.remediate` command runs automatically after Analyze.
It fixes the report's HIGH and MEDIUM findings, either all at once (the
default) or one by one with an approval for each. In one-by-one mode, each
finding is explained on its own (the problem with quoted text, why it matters,
the exact edit and what skipping it leaves), because the report is usually
out of view by then. It edits only the analyzed
feature's documents, leaves CRITICAL and LOW findings alone, and ends with the
next Spec Kit command to run in a copyable code block: Plan, Tasks or Converge
when its edits left documents stale, otherwise Analyze to confirm the fixes.
Run `/speckit-herberger-remediate mode=each I1 C1` to choose the mode or
limit it to specific findings.

## Spec dependencies, readiness and completion

Every `spec.md` declares its dependencies in exactly one `## Dependencies`
section, either `None` or one line per spec:

```markdown
## Dependencies

- [Herberger Platform](../20261221-210832-herberger-platform/spec.md): Client API operations and readiness contract
```

A spec that replaces another uses an optional `## Supersedes` section with the
same link format (the reason is optional). Free-form subsections such as
`### Carried-forward decisions` may follow the entries. `**Status**` is one of
`Draft`, `Ready` or `Implemented`.

`scripts/specs.py` is the single parser for these rules, shared by the hooks
below and the Spec Kit check and sync workflows. Run
`python extensions/herberger/scripts/specs.py check` to validate every spec.
It rejects malformed or missing sections, unknown or self references, loops,
dependencies on superseded specs, superseding an implemented spec, and any
reference to another spec in a spec's folder that is not declared.

| Hook | Command | Behavior |
|---|---|---|
| After Specify, Clarify, Plan | `speckit.herberger.dependencies` | Adds or updates `## Dependencies`. |
| Before Implement (first) | `speckit.herberger.readiness` | Read-only check of artifacts, consistency, dependencies, status and git state. Blocks implementation unless the spec is Ready and pushed. Run on its own, it offers to set `Ready`, commit and push when only publishing remains. |
| Before Implement (second) | `speckit.herberger.dispatch` | Local by default: adds `speckit:local` to the spec's issue and warns if GitHub already started. `/speckit-implement github` is reserved for the orchestrate workflow. |
| After Implement, after Converge | `speckit.herberger.complete` | Runs Converge once every task is done; sets `Implemented` when it converges, or back to `Ready` when it appends tasks. |

On GitHub, the Spec Kit sync workflow mirrors each spec to an issue labeled
`speckit:spec` with one `speckit:status:*` label (`draft`, `ready`,
`superseded`, `implementing`, `implemented`) and mirrors `## Dependencies` as
Blocked by links.

Once installed, edits under `extensions/herberger` are reinstalled
automatically: the Copilot `sessionStart` hook in `.github/hooks/` compares
the source with `.specify/extensions/herberger` and runs
`specify extension add --dev --force` when they differ.

The [MIT-licensed upstream command and helper](https://github.com/markusheiliger/speckit-factory/tree/4483c0b3558c90640348c0c55f100d09f136d78e/src/factory)
are bundled so installation does not require the Factory checkout.
