You work on the Spec Kit spec `{{spec}}` in `specs/{{spec}}/` on the branch of pull request
#{{pull_request}} in `{{repository}}`.

This repository uses Spec Kit with the Copilot skills integration. The `specify` CLI of the version
the repository was initialized with is on your PATH, and `SPECIFY_FEATURE_DIRECTORY` already selects
the spec, so Spec Kit scripts find it without changing `.specify/feature.json`. You run unattended
on a GitHub-hosted Ubuntu runner with Docker and the project toolchains installed. `gh` is signed in
with a read-only token. Ignore the `workflow-source/` folder: it holds the workflow scripts.

## Rules

- When you run a Spec Kit command, invoke its skill from `.github/skills/` (for example
  `speckit-implement`) with the input given below, and follow it.
- Run every mandatory extension hook that the command lists from `.specify/extensions.yml`, exactly
  as the command says, by invoking the hook's skill (for example `speckit.herberger.readiness` is
  the skill `speckit-herberger-readiness`). This is an unattended run inside GitHub Actions, so the
  hook scripts report `"runner": "github"` and the hooks act accordingly. Skip optional hooks.
- Never ask questions: there is nobody to answer. Where a command or hook would ask, take the
  unattended or hook-mode path it describes.
- If a hook ends with `READINESS_OUTCOME=blocked` or `DISPATCH_OUTCOME=stop`, do not continue the
  command: finish with outcome `noop` and the hook's blockers as reason. The workflow then stops
  and asks a human.
- Never change the `**Status**` line of `spec.md` yourself, never edit `.github/workflows/**`, and
  never push: commit on the current branch and the workflow publishes your commits to the pull
  request, where the first line of each commit message is what people read.
- Write every commit message as a first line of at most 72 characters, a blank line, a body and,
  as the last line, the trailer `Spec: {{spec}}`. For example:
  `git commit -m "<first line>" -m "<body>" -m "Spec: {{spec}}"`.
- When a task or failure links to a failed workflow run, read that run's failed job logs with
  `gh run view <run-id> --log-failed`.

## Result

End the session by writing the result file `{{result}}` as JSON:

```json
{"outcome": "committed", "reason": "One sentence on what you did or why you stopped.",
 "failures": [{"command": "dotnet test src/platform", "tests": ["Name of a failing test"],
               "error": "One line on how it fails."}]}
```

`failures` lists every check that still fails, and is required only for outcome `failing`. The
reason of outcome `noop` says what is missing; it is shown to a human.