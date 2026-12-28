# Feature Specification: Deterministic Keyboard Administration Regressions

**Feature Branch**: `main` (no feature branch created)

**Created**: 2026-12-28

**Status**: Ready

**Source issues**: #9

**Input**: User description: "based on issue https://github.com/markusheiliger/herberger/issues/9"

## Dependencies

- [Herberger Platform](../20261221-210832-herberger-platform/spec.md): Management Web UI, its real sign-in and session path, its browser regression suite and the quarantined keyboard-only administration walkthrough

## Sources and Scope

This specification is derived from the `## Spec input` of tracking issue
[#9](https://github.com/markusheiliger/herberger/issues/9), opened when the implementation of
[Herberger Platform](../20261221-210832-herberger-platform/spec.md) (issue #4, pull request #8)
stopped at task T480 and the maintainer quarantined the live keyboard-only administration
walkthrough under constitution Principle VII. It also follows the
[constitution](../../.specify/memory/constitution.md).

The behavior these regressions protect is already specified in
[Herberger Platform](../20261221-210832-herberger-platform/spec.md), User Story 2, scenario 6:
every administrative task in the Management Web UI can be completed by keyboard alone. This
specification adds no new administrative capability; it makes the automated evidence for that
behavior trustworthy.

**In scope**: the Management Web UI browser regression suite's sign-in and session setup, the
real sign-in and session path it exercises, keeping failure reports of failed browser runs, the
six evidenced intermittent failures listed under
Evidence, focused regressions for confirmed causes, and returning the quarantined walkthrough to
the default suite.

**Out of scope**: Platform behavior unrelated to sign-in and session establishment, access-policy
changes, quarantining further scenarios, and changes to the continuous-integration workflows.

**Affected components and boundaries** (constitution Principle V): the Management Web UI's
browser regression suite is changed. The Platform's sign-in and session behavior changes only if
the investigation proves a product defect there (FR-005); the Platform's authenticated HTTPS
boundary (Principle II) stays in place and is exercised, not bypassed, by the real sign-in
regressions. No Client, Staff Manager, Staff SDK or Staff Container behavior is changed.

### Evidence

Every occurrence is in the Management Web UI administration browser scenarios:

| Occurrence | Observed symptom | Task |
|------------|------------------|------|
| Live keyboard-only administration walkthrough | A full-suite run showed no signed-in session and never reached Members. The follow-up passed all 198 browser tests and three focused repetitions, with every walkthrough's sign-in and session check succeeding; the original run's logs were no longer available. | T480 |
| Background-result dismissal | The shared sign-in step timed out with no session; the scenario now uses an explicit session fixture. | T431 |
| Staff Manager dialog return | Only the first character of the typed name was submitted; the scenario now checks the draft and the submitted request. | T431 |
| Media reflow at 320 CSS pixels | A full-suite run could not reach the seeded video's Delete action; isolated runs passed. | T433 |
| Receipt focus with a frozen clock | An email-delivery denial stayed pending when the clock was advanced before polling was known to be scheduled. | T449 |
| Direct unknown-address entry | The page heading was missing before the first Tab in a full-suite run and one focused run. | T469 |

## Clarifications

### Session 2026-12-28

- Q: If the walkthrough's intermittent failure cannot be reproduced again, when is this spec done? → A: When the diagnostics (User Story 1) and the related-scenario setup (User Story 3) are in place and the walkthrough passes the repetition criteria; it then returns to the default suite even without a demonstrated cause, and a focused regression is required only when a cause is found.
- Q: Where do the required repeated runs (10 solo runs of the walkthrough, 3 full-suite runs) count as evidence? → A: On the same kind of machine the default build uses (a GitHub-hosted Linux runner), run automatically, with each run's pass or fail result and any failure reports recorded.
- Q: Should a failed browser run keep its failure reports somewhere other than the job log? → A: Yes; the failure reports (failing step, outcome, scenario and timing, without secrets) are also kept as a downloadable result of the failed run for 30 days; no browser traces or screenshots are kept.
- Q: If a repeated run fails and its failure report doesn't show a cause, what should happen to the walkthrough and the spec? → A: Record the failure in `evidence.md`, keep the walkthrough quarantined, and stop implementation as blocked; the spec stays open until a later run demonstrates a cause or passes the repetitions.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - A sign-in failure says which step failed (Priority: P1)

As a maintainer reviewing a failed browser run, I want the failure to state whether the sign-in
submission or the following session check failed, and how, so that I can tell a broken sign-in
from an unreliable test setup without rerunning the suite.

**Why this priority**: The quarantined walkthrough could not be diagnosed because the failed
run left only "no signed-in session". Without this, every later fix is a guess, and the
constitution forbids fixing a flaky test by guessing (Principle VII).

**Independent Test**: Make the sign-in submission fail, then separately make the session check
fail, each once with an error response and once with no response at all; confirm each failure
report names the failing step and its outcome and contains no password, token or cookie value.

**Acceptance Scenarios**:

1. **Given** a browser scenario that signs in through the real sign-in path, **When** the
   sign-in submission is rejected, **Then** the failure report names the sign-in submission as
   the failing step and states its response status.
2. **Given** a sign-in submission that succeeded, **When** the following session check returns
   no signed-in session, **Then** the failure report names the session check as the failing step
   and states its response status.
3. **Given** either step, **When** the request fails without any response (for example the
   connection is refused or aborted), **Then** the failure report states that no response was
   received and why the request failed.
4. **Given** any of these failure reports, **When** it is read, **Then** it contains no password,
   token or cookie value.
5. **Given** a browser run with at least one failure, **When** it ends, **Then** its failure
   reports are available as a downloadable result of that run for 30 days, independent of the job
   log.

---

### User Story 2 - The keyboard-only administration walkthrough is reliable again (Priority: P1)

As a club administrator who relies on the keyboard, I want the walkthrough that proves I can sign
in, invite a member, assign a coach, revoke access and archive a team by keyboard alone to run in
every default browser run, so that a regression in keyboard operability is caught before it
reaches my club.

**Why this priority**: While the walkthrough is quarantined, nothing in the default suite proves
the end-to-end keyboard path of the Platform spec's User Story 2 scenario 6, and the constitution
blocks further merges to the area until it is fixed or tracked (Principle VII).

**Independent Test**: On the same kind of machine the default build uses, run the walkthrough on
its own ten times in a row and the full default browser suite three times in a row, without
retries or quarantine; every run passes and each result is recorded.

**Acceptance Scenarios**:

1. **Given** the investigation finds the cause of the walkthrough's intermittent failure, **When**
   it is fixed, **Then** the cause is demonstrated by a focused regression that fails without the
   fix and passes with it.
2. **Given** the diagnostics of User Story 1 and the setup of User Story 3 are in place, **When**
   the walkthrough passes the repetition criteria (SC-002, SC-003), **Then** it runs in the default
   browser suite again, without quarantine, retries or a raised time limit, whether or not a cause
   was found.
3. **Given** the walkthrough, **When** it runs, **Then** it signs in through the real sign-in path
   and completes invitation, coach assignment, revocation and archiving using only Tab, Shift+Tab
   and Enter, and checks where focus lands after each step.
4. **Given** the cause lies in the test setup rather than the product, **When** it is fixed,
   **Then** no product behavior changes.

---

### User Story 3 - The related administration scenarios set up deterministically (Priority: P2)

As a maintainer, I want each of the five related administration scenarios that failed
intermittently to establish its own preconditions deterministically, so that a failure in any of
them points at the behavior it tests rather than at its setup.

**Why this priority**: These scenarios already pass after earlier targeted fixes, but they share
the same kind of setup race; confirming them prevents the next intermittent failure rather than
reacting to it.

**Independent Test**: For each of the five scenarios, show which precondition it depends on and
how it is established before the action under test; run each scenario repeatedly within the full
default suite and confirm it passes every time with its original behavioral assertions intact.

**Acceptance Scenarios**:

1. **Given** a scenario that does not test sign-in, **When** it needs a signed-in administrator,
   **Then** it establishes the session explicitly before the action under test, and fails with a
   setup failure, not a behavioral one, if the session cannot be established.
2. **Given** a scenario that depends on seeded data, a scheduled background check or a rendered
   page, **When** it starts its action under test, **Then** that precondition is confirmed first.
3. **Given** any of the five scenarios, **When** its setup is changed, **Then** every behavioral
   assertion it had before still applies, and none is weakened or removed.

---

### Edge Cases

- **The cause cannot be reproduced again**: no fix is guessed. Once the diagnostics of User Story 1
  and the setup of User Story 3 are in place and the walkthrough passes the repetition criteria
  (SC-002, SC-003), it returns to the default suite; a later recurrence is diagnosed from its
  failure report and tracked in a new issue.
- **A repetition run fails without a demonstrated cause**: the failure and its report are recorded
  with the repetition evidence, the walkthrough stays quarantined, no fix is made, and
  implementation stops as blocked. The spec stays open until a later run demonstrates a cause
  (FR-004) or the walkthrough passes the repetition criteria.
- **The cause is a product defect**: the product is fixed with a regression test that fails
  without the fix, in addition to the browser regression (FR-005).
- **A sibling scenario's cause differs from the walkthrough's**: it is fixed on its own evidence;
  one shared fix is not assumed for all six occurrences.
- **A request fails with no response at all**: it is reported as such and never as a timeout or
  an empty session.
- **A fix would need a longer time limit, a retry or a weaker assertion**: it is not accepted
  (FR-007).

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Every browser scenario that signs in through the real sign-in path MUST report a
  sign-in failure as either a failed sign-in submission or a failed session check, with that
  step's response status.
- **FR-002**: A sign-in submission or session check that fails without any response MUST be
  reported as having received no response, together with the reason the request failed.
- **FR-003**: Failure reports, test output and retained test artifacts MUST NOT contain
  passwords, tokens or cookie values.
- **FR-004**: When the investigation finds the cause of the walkthrough's intermittent failure, the
  cause MUST be demonstrated before it is fixed, by a focused regression that fails without the fix
  and passes with it. When no cause is found, no fix is made for it; a failed repetition run
  without a demonstrated cause keeps the walkthrough quarantined and stops implementation as
  blocked, with the failure recorded.
- **FR-005**: Product behavior MUST change only when the investigation shows a product defect;
  such a change MUST ship with a regression test that fails without it.
- **FR-006**: The default browser suite MUST run the keyboard-only administration walkthrough
  again, signing in through the real sign-in path and completing invitation, coach assignment,
  revocation and archiving by keyboard alone, with a focus check after each step.
- **FR-007**: Fixes MUST NOT raise time limits, add automatic retries, weaken or remove
  assertions, or quarantine further scenarios.
- **FR-008**: Each of the five related administration scenarios listed under Evidence MUST
  confirm the preconditions its action under test depends on before that action starts, while
  keeping every behavioral assertion it had.
- **FR-009**: A scenario that does not test sign-in MAY use an explicitly established session
  instead of the real sign-in path; a failure to establish it MUST be reported as a setup failure.
- **FR-010**: The temporary quarantine of the walkthrough and its documented exception MUST be
  removed once the diagnostics (FR-001 to FR-003) and the related-scenario setup (FR-008) are in
  place and the walkthrough meets SC-002 and SC-003, whether or not a cause was found.
- **FR-011**: The default browser suite MUST keep at least one scenario that signs in through the
  real sign-in path and at least one that checks keyboard operation and focus, whether or not the
  walkthrough is quarantined.
- **FR-012**: A browser run with at least one failure MUST keep its failure reports (failing step,
  outcome, scenario and timing) as a downloadable result of that run for 30 days, in addition to
  the job log. Browser traces and screenshots MUST NOT be kept.

### Key Entities

- **Sign-in attempt**: one real sign-in in a browser scenario, consisting of a sign-in submission
  and a following session check, each with an outcome (response status, or no response and its
  reason).
- **Failure report**: the record of one failed scenario in a browser run: the scenario, the failing
  step, its outcome and timing; it never contains secrets and is kept with the run for 30 days.
- **Quarantine exception**: the documented temporary removal of a scenario from the default suite,
  with its tracking issue and its removal condition.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: When a cause is found, the focused regression for it fails on the code before the
  fix and passes after it.
- **SC-002**: The keyboard-only administration walkthrough passes 10 consecutive focused runs.
- **SC-003**: The full default browser suite passes 3 consecutive runs with no retries and no
  quarantined scenarios.
- **SC-004**: In each of the four sign-in failure cases (submission rejected, submission without
  response, session check without a session, session check without response), the failure report
  names the failing step and its outcome.
- **SC-005**: None of the failure reports or retained artifacts from SC-004 contains a password,
  token or cookie value, and after a failed run its failure reports can be downloaded from that
  run.
- **SC-006**: Each of the five related scenarios passes in every one of the SC-003 runs with all
  of its original behavioral assertions.
- **SC-007**: The runs for SC-002, SC-003 and SC-006 take place automatically on the same kind of
  machine the default build uses (a GitHub-hosted Linux runner), and each run's pass or fail result
  and any failure reports are recorded.

## Assumptions

- The Management Web UI, its sign-in path and its browser regression suite exist as delivered by
  [Herberger Platform](../20261221-210832-herberger-platform/spec.md), and the walkthrough is
  quarantined there with issue #9 as its tracking issue. This spec replaces #9 (`**Source issues**`),
  so its own GitHub issue tracks the quarantine once #9 is closed as a duplicate of it.
- "Focused runs" means running only the walkthrough; "consecutive" means without any failing run
  in between and without changes to the code under test.
- The original failing run's logs are unavailable, so any cause must be demonstrated anew; the
  diagnostics of User Story 1 come first so that a recurrence is diagnosable.
- The five related scenarios currently pass; their part of this work confirms and, where needed,
  hardens their setup rather than repairing a known failure.
