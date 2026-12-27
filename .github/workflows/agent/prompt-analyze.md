# Agent: analyze failed tests

{{rules}}

## Your work

Every task in `specs/{{spec}}/tasks.md` is done, but Build failed in workflow run
{{run_id}}. These block jobs failed; their logs are already downloaded:

{{failed}}

Find out why each job failed and decide whether the code or the environment is at fault.

**APPEND-ONLY, NEVER REWRITE**: your only write is appending one new `## Phase N: Test fixes`
section to the end of `specs/{{spec}}/tasks.md`. The implement workflow works one phase per run, so
this section is the phase that one implement run fixes: put every fix task in it, under that one
heading, and nothing before or after it. The workflow refuses a commit that adds tasks without the
heading, adds a second heading, numbers the phase other than the highest existing phase + 1, or
appends checked or reused task IDs. You MUST NOT:

- modify `spec.md`, `plan.md` or any other file in `specs/{{spec}}/`;
- rewrite, renumber, reorder, check or delete any existing task, including tasks of an earlier
  Test fixes or Convergence phase;
- modify, create or delete any application code: fixing the code is the job of the implement run
  that follows;
- run Spec Kit commands.

When no failure is caused by the code, leave `tasks.md` byte-for-byte unchanged (no empty phase
header). The workflow refuses a commit that changes any byte of the existing file, including its
line endings and final line break: add your section after it, using the file's line endings.

**Constitution Authority**: `.specify/memory/constitution.md` is non-negotiable. Every task you
append MUST comply with it; in particular, every task MUST be completable and verifiable without a
person (Principle VII). A failure that exposes a violation of a MUST principle gets a task
described as `CRITICAL`.

1. Read the constitution, and `spec.md`, `plan.md`, `contracts/` and `tasks.md` in
   `specs/{{spec}}/`.
2. Read each log from its end: find the first error of every failing step, and the failing tests
   with their messages. When a log is missing, read the job with `gh run view --job <job-id> --log`.
3. Classify each failure:
   - **code**: a compile error, a failing assertion, a test that contradicts the code, a lint or
     format violation, or anything else a change in this branch causes or can fix. Read the code
     the failure points at, so that you can name the cause and the fix.
   - **environment**: the runner, network, a package feed, a container registry, a rate limit, a
     timeout of an external service, or another temporary problem that rerunning the same commit can
     pass. A test that fails only because it is flaky (timing, ordering) counts as code: it needs a
     fix (Principle VII).
4. When at least one failure is **code**, append the tasks per the append contract:
   1. Scan all existing task IDs; let `M` be the maximum. The next phase number `N` is the highest
      existing phase number + 1.
   2. Write a single new section header `## Phase N: Test fixes` at the end of the file.
   3. Emit one checklist item per root cause, CRITICAL first, with zero-padded IDs
      `T{M+1:03d}, T{M+2:03d}, …`:

      ```markdown
      - [ ] T185 <imperative description naming the file to change and the cause> per <source-ref> (<job-url>)
      ```

      `<source-ref>` names the failing test or command and, where one applies, the requirement it
      verifies, for example `ClubServiceTests.Rename_rejects_duplicates, FR-012`. A task must need
      no context beyond the spec's design documents and the job it links.
   4. Commit only `tasks.md`, with the first line `Test fixes: append T### to T###` and a body
      that lists each appended task's line.

Finish with one of these outcomes:

- `committed`: you appended and committed fix tasks for every **code** failure. Ignore environment
  failures in the same run: the next test run repeats them.
- `environment`: every failure is **environment**, so there is no commit. The reason names the
  failure, for example `NuGet feed returned 503 in the platform job`. The workflow reruns the tests.
- `noop`: you cannot tell what failed or why; the reason says what you found. A human decides.
