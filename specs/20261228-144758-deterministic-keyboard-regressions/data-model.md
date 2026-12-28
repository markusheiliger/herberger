# Data Model: Deterministic Keyboard Administration Regressions

This feature stores nothing in the Platform. Its entities exist only in browser test runs and in
the failure reports they keep.

## Sign-in attempt

One real sign-in in a browser scenario, observed from just before submission until the session
check settles or the test's own time limit ends (research R1).

| Field | Description | Rules |
|-------|-------------|-------|
| `scenario` | Title of the test that signed in | Required |
| `submission` | Outcome of the sign-in submission | A step outcome; `not-observed` when no submission was sent |
| `sessionCheck` | Outcome of the session check that follows | A step outcome; `not-observed` when the submission failed or no check was sent |
| `failingStep` | `submission`, `session-check` or `none` | The first step whose outcome differs from the expected one |

**Step outcome**:

| Field | Description | Rules |
|-------|-------------|-------|
| `kind` | `response`, `no-response` or `not-observed` | Required |
| `status` | HTTP status | Only for `response` |
| `reason` | Why the request failed (for example `net::ERR_CONNECTION_REFUSED`) | Only for `no-response` |
| `elapsedMs` | Time from submission start to this outcome | Present unless `not-observed` |

Never recorded: request or response headers, bodies, cookies, tokens, typed values.

## Failure report

The record of one failed test in a browser run; its exact format is
[contracts/failure-report.md](contracts/failure-report.md).

| Field | Description |
|-------|-------------|
| `scenario` | Test title and file |
| `failingStep` | Title of the innermost failed step created with `test.step` (Playwright's own action steps, whose titles can contain typed values, are ignored): a `setup: …` step, `sign-in submission`, `session check`, or the action under test; `null` when no `test.step` failed |
| `category` | `setup` for a `setup: …` step, and for a `sign-in submission` or `session check` step in any test other than the keyboard-only walkthrough and the tests in `e2e/diagnostics.spec.ts`; `behavior` otherwise |
| `signIn` | The sign-in attempt, when the test signed in through the real sign-in path |
| `error` | The assertion or error message, redacted (research R3) |
| `startedAt`, `durationMs` | Timing of the test |

Every string in a failure report is redacted (research R3) before it is written.

Lifecycle: created only for failed tests; written to `e2e-results/failures.json` when the run has
at least one failure; kept with the run as a downloadable result for 30 days, then deleted by
GitHub.

## Quarantine exception

The documented temporary removal of the walkthrough from the default suite.

| State | Meaning | Transition |
|-------|---------|------------|
| Active | The walkthrough is `test.fixme`; the Platform plan documents the exception with issue #9, now replaced by this spec's issue | → Resolved when FR-010's conditions hold; stays Active when a repetition run fails without a demonstrated cause |
| Resolved | The walkthrough runs in the default suite; the Platform plan notes the exception was resolved by this feature; this spec's issue closes with the spec | Final |

## Repetition evidence

One row per repetition run in `evidence.md` (research R6): command, commit, start time, passed and
failed counts, and the failure report of any failed test. Consecutive counts reset on a failure.
