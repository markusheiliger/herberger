---
name: speckit-herberger-dependencies
description: 'Add or update the spec''s ## Dependencies section after /speckit-specify,
  /speckit-clarify and /speckit-plan.'
compatibility: Requires spec-kit project structure with .specify/ directory
metadata:
  author: Markus Heiliger
  source: extension:herberger
  version: 0.6.0
---

# Herberger Dependencies Skill

# Dependencies

Runs after the native specify, clarify and plan commands. Keeps the spec's `## Dependencies`
section complete, so the readiness check passes and Spec Kit sync can mirror the dependencies as
**Blocked by** links between the specs' GitHub issues.

## User Input

```text
$ARGUMENTS
```

The input is optional. It may name a feature directory; otherwise use the feature the native
command just worked on.

## Format

The section appears exactly once in `spec.md`, right after the header block (before
`## Supersedes` or the first other `##` section). It contains either exactly one line `None`, or
one line per spec this spec depends on:

```markdown
## Dependencies

- [Herberger Platform](../20261221-210832-herberger-platform/spec.md): Client API operations and readiness contract
```

- The link text is the other spec's title, the target is `../<spec-id>/spec.md`, and the text after
  the colon says what this spec needs from it.
- A spec depends on another when it needs that spec's contracts or delivered capabilities before it
  can be implemented. Replacing a spec is not a dependency: that belongs in `## Supersedes`, which
  uses the same link format without the colon text being required.
- Link the other spec wherever the prose relies on it, so the dependency is visible to the script.

## Rules

- Edit only the `## Dependencies` section of the feature's `spec.md`. Never change other sections,
  other specs, or the `**Status**` field.
- Never declare a spec that does not exist, the spec itself, or a superseded spec (declare its
  replacement instead).
- Keep existing entries unless they are clearly no longer needed; when you remove one, say why.

## Steps

1. Run `python3 .specify/extensions/herberger/scripts/specs.py parse <feature directory>` from the project root and parse the JSON it prints.
   A non-zero exit code means the spec has errors; the JSON is still printed.
2. Add every spec listed in `undeclared` (each has references in this spec's folder) with a reason
   taken from how the folder uses it.
3. Read `spec.md` and, if present, `plan.md`, `research.md` and `contracts/`. For each statement that
   relies on another spec's contracts or capabilities without linking it, link that spec in the
   prose and add it to the section.
4. If nothing depends on another spec, the section is `None`. Create the section if it is missing.
5. Run `python3 .specify/extensions/herberger/scripts/specs.py parse <feature directory>` again and fix any remaining error it reports for the
   section.

## Output

List the dependencies added, kept and removed, each with its reason, or say the section is `None`.
