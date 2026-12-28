---
name: speckit-herberger-issue
description: 'Start a spec from a GitHub issue: /speckit-specify #<number> uses the
  issue''s Spec input.'
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.8.0
---

# Herberger Issue Skill

# Issue

Runs before the native specify command and before the timestamp hook. When the feature
description is only a GitHub issue reference, replace it with that issue's `## Spec input`
section (the format tracking issues from a stopped GitHub implementation use), so the spec starts
from everything the issue already settled. Otherwise do nothing.

## User Input

```text
$ARGUMENTS
```

The input is the feature description passed to the specify command.

## Rules

- Act only when the whole input, trimmed, is one issue reference: `#123`, `owner/repo#123` or an
  issue URL. Any other text, including a description that merely mentions an issue, is a
  description: report outcome `skip`.
- Never create, edit, label or close issues, and never create directories, files or branches.
- Do not summarize, shorten or reword the resolved description: pass it on verbatim.

## Steps

1. If the input is not one issue reference, report outcome `skip`.
2. Run `python .specify/extensions/herberger/scripts/issue.py <reference>` from the project root and parse the single JSON object it prints.
   A non-zero exit code means `status` is `error`; the JSON is still printed.
3. If `status` is `error`, report outcome `error` with the helper's `error` and how to fix it
   (for example `gh auth login`). Do not continue with the reference as the description.
4. If `state` is not `OPEN`, say that the issue is closed and continue.
5. If `has_spec_input` is false, say that the issue has no `## Spec input` section, so its whole
   body is the description and clarify may need more questions. Report outcome `resolved`.
6. Otherwise report outcome `resolved`.

## Output

When the outcome is `resolved`, show the `feature_description` in a fenced `text` block, then
end your response with these lines (omit the second line unless the outcome is `resolved`):

```text
ISSUE_OUTCOME=<resolved|skip|error>
SOURCE_ISSUE=<url>
```

When the outcome is `resolved`, the native specify command and every later `before_specify` hook
must use the fenced `feature_description` as the feature description, verbatim, in place of the
issue reference. Its first line, `Source issue: <url>`, links the spec to the issue: the
dependencies hook after specify records it in the spec's `**Source issues**` field. When the
outcome is `error`, the native specify command must stop and report the error instead of
creating a spec from the bare reference.
