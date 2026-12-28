# Research: Deterministic Keyboard Administration Regressions

All references to code are to the Management Web UI browser suite as delivered by
[Herberger Platform](../20261221-210832-herberger-platform/spec.md):
`src/platform/src/Herberger.Platform.ManagementUi/e2e/` (Playwright 1.66, one worker, one shared
Platform stamp started by `e2e/global-setup.ts` with a seeded administrator and coach), run by
`npm run e2e` from the Platform block's own test action `src/platform/actions/test/action.yml`.

## R1. How a sign-in attempt is observed

**Decision**: A small observer, started before the sign-in is submitted, listens to the page's
`response` and `requestfailed` events for the sign-in submission (`POST …/auth/sign-in`) and the
following session check (`GET …/me`), and records for each step either the response status or
the failure reason (`request.failure().errorText`), plus the elapsed time. It never reads request
or response headers or bodies. Both the shared `signIn` helper and the keyboard walkthrough use
it; when the expected outcome is not met, the observer's record decides the failure message
(FR-001, FR-002) and is attached to the test result.

**Rationale**: The walkthrough submits by keyboard and only asserts that the Members heading gets
focus, so its failure could only say "no session". `waitForResponse` (used by `signIn`) waits for a
response and times out when a request fails without one, so it cannot report FR-002's
"no response". Event listeners registered before submission see both outcomes and cannot miss a
fast response. Not touching headers or bodies keeps cookies, tokens and passwords out by
construction (FR-003).

**Alternatives considered**: Playwright traces or HAR files (record headers, typed text and
cookies; rejected by FR-003 and clarification 3); server-side request logging (needs Platform
changes for a test-only purpose and is not in the browser run's results).

## R2. Where failure reports go

**Decision**: Each failed test attaches its failure report (see
[contracts/failure-report.md](contracts/failure-report.md)) as a JSON attachment. A small custom
Playwright reporter, `e2e/failure-reporter.ts`, added next to the default list reporter in
`playwright.config.ts`, writes every failed test's report to `e2e-results/failures.json` when the
run has at least one failure. The Platform block's test action uploads that folder with
`actions/upload-artifact@v7`, only on failure (`if: failure()`), with `retention-days: 30` and a
name unique to the run attempt and job. No traces, screenshots or videos are configured or kept.

**Rationale**: The constitution places a block's test behavior in `src/<block>/actions/test`, so
the build workflow and the implement agent both get the artifact without any workflow change
(the spec keeps CI workflows out of scope). A downloadable result outlives the job log problem
that stalled T480 (clarification 3).

**Alternatives considered**: Job log only (the original problem); a step summary (size-limited
and not downloadable); uploading Playwright's `test-results/` folder (contains attachments of
every kind, including any future trace).

## R3. Keeping secrets out of test output

**Decision**:

- Password fields are filled by a `keyboardFillSecret` helper that checks the typed value with a
  boolean comparison and a message naming the field, never with `toHaveValue(secret)`, whose
  failure message would print the password.
- The failure reporter redacts the seeded passwords from `e2e/environment.ts` and any value
  following `cookie`, `set-cookie` or `authorization` in every string it writes (error text and
  step titles), as a second line of defense. It takes the failing step only from `test.step`
  steps, because Playwright's own action step titles can contain the typed value.
- A diagnostics test forces each of the four sign-in failure cases and asserts that the reports
  contain none of the seeded passwords and no cookie or token values (SC-004, SC-005).

**Rationale**: FR-003 covers the job log as well as the artifact. Assertion messages are the
only place the current suite could print a secret: `keyboardFill(page, password, value)`
asserts `toHaveValue(value)`.

**Alternatives considered**: Redaction only (depends on knowing every secret; kept as the
second line); masking in the default reporter (not configurable).

## R4. Investigating the walkthrough's failure

**Decision**: Diagnostics first (R1 to R3), then the repeated runs on the runner (R6). Each
recorded failure is classified by its report before any fix. Candidate causes, to be confirmed
or excluded by evidence, not assumed:

| Hypothesis | What the report would show | Demonstrating regression |
|------------|---------------------------|--------------------------|
| H1. Keyboard submission is not acted on (focus or form state when Enter is pressed) | No sign-in submission observed | Press Enter in the observed state; the submission is missing without the fix |
| H2. The shared administrator is locked out after earlier failed sign-ins (Identity lockout is enabled) | Sign-in submission rejected | Exhaust the attempts with an isolated member; sign-in is rejected |
| H3. The session is not established or is invalidated after a successful submission (cookie or security stamp changed by an earlier test) | Submission 200, session check 401 or 403 | Reproduce the earlier change before sign-in; the session check fails |
| H4. The Platform did not answer (restart, readiness, connection) | Either step with no response | Abort the request; the report shows no response |

A cause is fixed only when a focused regression demonstrates it (FR-004); a product defect is
fixed in the product with its own regression test (FR-005). If no failure recurs during the
repeated runs, no fix is made and the walkthrough is reinstated (clarification 1). If a failure
recurs and its report demonstrates no cause, no fix is made either: the failure is recorded, the
walkthrough stays quarantined, and implementation stops as blocked with the spec open
(clarification 4).

**Rationale**: The follow-up runs never reproduced the failure, and the original logs were lost;
guessing a fix would violate Principle VII and could hide a product defect.

## R5. The related scenarios' preconditions

**Decision**: Each related scenario confirms its precondition inside a step titled
`setup: <precondition>` before its action under test, so a precondition failure is reported as
a setup failure (FR-009) with that step as the failing step.

| Scenario (task) | Precondition to confirm before the action |
|-----------------|-------------------------------------------|
| Background-result dismissal (T431) | The explicit administrator session (`stubAdministrator`) is routed before the first navigation, and the page shows the signed-in shell |
| Staff Manager dialog return (T431) | The dialog's name field holds the whole typed name before submission |
| Media reflow at 320 CSS pixels (T433) | The seeded video's row and its Delete action are rendered before the reflow checks |
| Receipt focus with a frozen clock (T449) | The receipt polling request has been scheduled before the clock is advanced |
| Direct unknown-address entry (T469) | The document and its page heading are loaded before the first Tab |

Existing behavioral assertions stay unchanged (FR-008); the audit adds or tightens only the
setup confirmations.

**Rationale**: The table is the evidence list from the spec; each earlier fix addressed one
symptom, and naming the setup step makes the next failure self-classifying.

## R6. Repeated-run evidence

**Decision**: The repetition runs execute automatically on a GitHub-hosted Linux runner, in the
implementation agent's job (which runs on `ubuntu-latest` for up to 360 minutes; the T480
follow-up ran the full suite and three focused repetitions in one session):

- Walkthrough: `npx playwright test -g "<walkthrough title>" --repeat-each=10 --retries=0`
- Full suite, three times: `npx playwright test --retries=0`

Each run's command, commit, start time, passed and failed counts, and failure report (if any)
are recorded in `specs/20261228-144758-deterministic-keyboard-regressions/evidence.md`
(SC-007). A failing run resets the consecutive count and is classified under R4.

**Rationale**: Clarification 2 requires the same kind of machine as the default build;
recording each run makes the criteria reviewable without rerunning them.

**Alternatives considered**: Real build-workflow runs only (slower and not controllable from a
task); a developer machine (rejected by clarification 2).

## R7. Removing the quarantine

**Decision**: When R6's criteria hold with the diagnostics and setup confirmations in place,
`test.fixme` becomes `test` for the walkthrough, its quarantine comment is removed, and the
"Temporary testing exception" paragraph in
[Herberger Platform's plan](../20261221-210832-herberger-platform/plan.md) is replaced by a note
that the exception was resolved by this feature (FR-010). The walkthrough keeps its real
keyboard sign-in and focus checks (FR-006); the suite keeps its other real sign-in and keyboard
scenarios regardless (FR-011).

**Rationale**: The exception's approval and removal condition were recorded there under
Principle VII; leaving it would misstate the suite's coverage.
