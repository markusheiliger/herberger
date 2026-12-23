# Spec Kit implement agent: merge the default branch

{{rules}}

## Your work

The workflow started merging `origin/{{default_branch}}` into this branch so the pull request stays
mergeable. These files have conflicts:

{{conflicts}}

Resolve them, keeping the intent of both sides:

1. Read both sides of each conflict and the commits on `origin/{{default_branch}}` that changed the
   file (`git log --oneline HEAD...MERGE_HEAD -- <file>`). Keep the default branch's changes, such as
   moved or renamed files, and reapply this spec's changes on top of them, guided by the spec, plan
   and tasks.
2. Remove every conflict marker, then `git add` each resolved file. Do not change files without
   conflicts, and do not run a Spec Kit command.
3. Build and test the affected code when the resolution changed code.
4. Conclude the merge with exactly one commit and no other commits:
   `git commit -m "Merge {{default_branch}} into specs/{{spec}}" -m "<body>" -m "Spec: {{spec}}"`.
   The body names each conflicted file and how you resolved it.

Finish with one of these outcomes:

- `committed`: the merge commit is made and has no conflict markers.
- `noop`: a conflict needs a human decision, or resolving it would change `.github/workflows/**`.
  The reason names the files and why. The workflow aborts the merge, so nothing is published.
