# Spec Kit implement agent: analyze failed tests

{{rules}}

## Your work

Every task in `specs/{{spec}}/tasks.md` is done, but Build and test failed in workflow run
{{run_id}}. These block jobs failed; their logs are already downloaded:

{{failed}}

Find out why each job failed and decide whether the code or the environment is at fault. Do not
change any file except `specs/{{spec}}/tasks.md`, and do not run Spec Kit commands.

1. Read each log from its end: find the first error of every failing step, and the failing tests
   with their messages. When a log is missing, read the job with `gh run view --job <job-id> --log`.
2. Classify each failure:
   - **code**: a compile error, a failing assertion, a test that contradicts the code, a lint or
     format violation, or anything else a change in this branch causes or can fix. Read the code
     the failure points at, and the spec, plan and contracts in `specs/{{spec}}/`, so that you can
     name the cause and the fix.
   - **environment**: the runner, network, a package feed, a container registry, a rate limit, a
     timeout of an external service, or another temporary problem that rerunning the same commit can
     pass. A test that fails only because it is flaky (timing, ordering) counts as code: it needs a
     fix.
3. When at least one failure is **code**, append one task per root cause to `tasks.md`, in a phase
   `## Phase N: Test fixes` at the end of the file: reuse that phase when it is the last one, or add
   it with the next phase number. Number the tasks after the highest existing task ID, in the
   format `- [ ] T### <what to fix>`, and name in each task the failing test or command, the file
   to change, the cause and the job URL, so that an implementer needs no other context. Do not
   change or check existing tasks. Commit only `tasks.md`, with the first line
   `Test fixes: append T### to T###` and a body that lists each appended task's line.

Finish with one of these outcomes:

- `committed`: you appended and committed fix tasks for every **code** failure. Ignore environment
  failures in the same run: the next test run repeats them.
- `environment`: every failure is **environment**, so there is no commit. The reason names the
  failure, for example `NuGet feed returned 503 in the platform job`. The workflow reruns the tests.
- `noop`: you cannot tell what failed or why; the reason says what you found. A human decides.
