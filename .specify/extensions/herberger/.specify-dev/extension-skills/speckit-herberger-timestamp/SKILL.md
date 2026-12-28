---
name: speckit-herberger-timestamp
description: Use UTC for timestamp-based spec directory prefixes before /speckit-specify
  runs.
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.7.0
---

# Herberger Timestamp Skill

# Timestamp

Runs before the native specify command. When the project uses timestamp numbering, supply
`SPECIFY_FEATURE_DIRECTORY` with a UTC timestamp prefix; otherwise do nothing so native Spec Kit
behavior applies unchanged.

## User Input

```text
$ARGUMENTS
```

The input is the feature description passed to the specify command. When the issue hook ran
before this one and reported `ISSUE_OUTCOME=resolved`, the feature description is its resolved
description, not the issue reference. Also consider any `SPECIFY_FEATURE_DIRECTORY` the user
provided explicitly in this conversation.

## Rules

- Never create directories or files, write `.specify/feature.json`, or create, switch or rename
  branches. The native specify command does all of that.
- Do not restate or reinterpret the native specify rules. The skill file named below is the only
  authority for numbering precedence, explicit-directory handling, short-name generation and
  directory construction. The only change you make is the timestamp value: use `utc_timestamp`
  instead of the local time.
- Run the helper once and reuse its `utc_timestamp`; never compute a timestamp yourself.

## Steps

1. Run `python3 .specify/extensions/herberger/scripts/timestamp.py` from the project root and parse the single JSON object it prints. A non-zero exit
   code means `status` is `error`; the JSON is still printed.
2. If the user provided `SPECIFY_FEATURE_DIRECTORY` explicitly, or `explicit_feature_directory` is
   not null, report outcome `skip`.
3. If `status` is `error`:
   - If `feature_numbering` or `branch_numbering` is `timestamp`, report outcome `error` with the
     helper's `error` message and how to fix it. Do not supply a directory, and do not fall back to
     local time.
   - Otherwise report outcome `skip`.
4. Read the file at `specify_skill_path`. Following its instructions for resolving and
   constructing the feature directory, determine the effective numbering mode. If it is not
   timestamp, report outcome `skip`.
5. Construct the directory exactly as that file describes for timestamp numbering, using
   `utc_timestamp` as the timestamp prefix and the short name derived from the feature description
   as that file describes. If that file requires a notice for the setting in use (for example a
   deprecation warning), include it in your response, because the native command will not
   generate it when a directory is supplied. Report outcome `set`.

## Output

End your response with these lines (omit the second line unless the outcome is `set`):

```text
TIMESTAMP_OUTCOME=<set|skip|error>
SPECIFY_FEATURE_DIRECTORY=<constructed directory>
```

When the outcome is `set`, the native specify command must treat `SPECIFY_FEATURE_DIRECTORY` as
explicitly provided and use it as-is.
