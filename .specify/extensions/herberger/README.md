# Herberger Spec Kit extension

From an initialized Spec Kit project, install this directory with
`specify extension add --dev "<absolute path to extensions/herberger>"`.
Requires Spec Kit 1.4.8 or later and Python 3.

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

Once installed, edits under `extensions/herberger` are reinstalled
automatically: the Copilot `sessionStart` hook in `.github/hooks/` compares
the source with `.specify/extensions/herberger` and runs
`specify extension add --dev --force` when they differ.

The [MIT-licensed upstream command and helper](https://github.com/markusheiliger/speckit-factory/tree/4483c0b3558c90640348c0c55f100d09f136d78e/src/factory)
are bundled so installation does not require the Factory checkout.
