# Herberger Spec Kit extension

From an initialized Spec Kit project, install this directory with
`specify extension add --dev "<absolute path to extensions/herberger>"`.
Requires Spec Kit 1.4.8 or later and Python 3.

The `speckit.herberger.timestamp` command runs automatically before Specify.
It uses UTC for timestamp-numbered spec directories and leaves explicit paths
and sequential numbering alone. Specify still creates the directory and files.
Do not install this alongside Factory's equivalent Timestamp hook; use
`specify extension list --json` to check the installed hooks.

The `speckit.herberger.remediate` command runs automatically after Analyze.
It fixes the report's HIGH and MEDIUM findings, either all at once (the
default) or one by one with an approval for each. It edits only the analyzed
feature's documents, leaves CRITICAL and LOW findings alone, and ends with the
next Spec Kit command to run in a copyable code block: Plan, Tasks or Converge
when its edits left documents stale, otherwise Analyze to confirm the fixes.
Run `/speckit-herberger-remediate mode=each I1 C1` to choose the mode or
limit it to specific findings.

The [MIT-licensed upstream command and helper](https://github.com/markusheiliger/speckit-factory/tree/4483c0b3558c90640348c0c55f100d09f136d78e/src/factory)
are bundled so installation does not require the Factory checkout.
