---

description: "Task list for Deterministic Keyboard Administration Regressions"
---

# Tasks: Deterministic Keyboard Administration Regressions

**Input**: Design documents from `specs/20261228-144758-deterministic-keyboard-regressions/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/failure-report.md, quickstart.md

**Tests**: Included. The spec requires tests for the diagnostics (SC-004, SC-005) and a focused regression for any cause found (FR-004, SC-001).

**Organization**: Tasks are grouped by user story. User Story 2's reinstatement needs User Stories 1 and 3 (FR-010), so it is the final phase.

All paths below are relative to the repository root. `ui/` is short for
`src/platform/src/Herberger.Platform.ManagementUi/` in this file only; write the full path in code
and commits. Run browser tests from `ui/` with `--retries=0`.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (US1, US2, US3)

---

## Phase 1: Setup

**Purpose**: Keep the new run output out of source control.

- [ ] T001 Add `e2e-results/` next to `test-results/` in `.gitignore` so failure reports written by the reporter are never committed (research R2)

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The observer and the reporter that every story's failure reports depend on.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete

- [ ] T002 [P] Create `ui/e2e/sign-in-observer.ts`: a function that, started before a sign-in is submitted, listens to the page's `response` and `requestfailed` events for `POST …/api/management/v1/auth/sign-in` and the following `GET …/api/management/v1/me`, never reading headers or bodies (research R1, FR-003). It returns a sign-in attempt with the fields of `data-model.md` Sign-in attempt.scenario, Sign-in attempt.submission, Sign-in attempt.sessionCheck and Sign-in attempt.failingStep, each step an outcome with Step outcome.kind, Step outcome.status, Step outcome.reason and Step outcome.elapsedMs, and a function that turns an attempt and the expected statuses into the messages of the "Sign-in failure messages" table in `contracts/failure-report.md`
- [ ] T003 [P] Create `ui/e2e/failure-reporter.ts`: a Playwright reporter that, when a run has at least one failed test, writes `e2e-results/failures.json` in the format of `contracts/failure-report.md` (`version` 1, `run.startedAt`, `run.commit` from `GITHUB_SHA` or null). Each entry carries the fields of `data-model.md` Failure report.scenario, Failure report.failingStep, Failure report.category, Failure report.signIn (from the test's `sign-in-attempt` JSON attachment, omitted when absent), Failure report.error, Failure report.startedAt and Failure report.durationMs. It writes nothing when no test failed, and redacts the seeded passwords from `ui/e2e/environment.ts` and any value after `cookie`, `set-cookie` or `authorization` in every string it writes (research R3)
- [ ] T004 Register `./e2e/failure-reporter.ts` next to the `list` reporter in `ui/playwright.config.ts`, and set `trace`, `screenshot` and `video` to `'off'` explicitly so no run keeps them (FR-012)

**Checkpoint**: Failures produce `e2e-results/failures.json`; nothing else changes yet.

---

## Phase 3: User Story 1 - A sign-in failure says which step failed (Priority: P1) 🎯 MVP

**Goal**: Every real sign-in failure names the failing step and its outcome, contains no secrets, and is kept with a failed run for 30 days.

**Independent Test**: quickstart.md §1 and §2 pass.

### Tests for User Story 1

- [ ] T005 [P] [US1] Create `ui/e2e/diagnostics.spec.ts` against the running Platform from `e2e/global-setup.ts`. For each case, route the request with `page.route`, sign in through the observer from T002 and assert the message from the contract's table and Sign-in attempt.failingStep (`data-model.md`): submission fulfilled with 401; submission aborted; session check fulfilled with 401 after a real submission; session check aborted; and no submission sent. In every case assert the messages and the attempt JSON contain neither seeded password from `e2e/environment.ts` nor any `Set-Cookie` value the browser received (SC-004, SC-005)
- [ ] T006 [P] [US1] Create `ui/e2e/failure-reporter.spec.ts` that drives the reporter from T003 with one failed test (with a `sign-in-attempt` attachment, an error containing a seeded password and a `cookie: x=y` fragment, and a failed Playwright `fill` action step whose title contains the seeded password inside a failed `test.step('sign-in submission')`) and one passed test, and asserts that `failures.json` contains only the failed test in the contract's format, with `sign-in submission` as Failure report.failingStep (`data-model.md`) and no secret anywhere in the file, and that a run with only passing tests writes no file (quickstart §2)

### Implementation for User Story 1

- [ ] T007 [US1] In `ui/e2e/administration.spec.ts`, add `keyboardFillSecret(page, field, value, name)` that types the value by keyboard and checks it with a boolean comparison whose message names only the field, and use it wherever a password is typed (today `keyboardFill(page, page.getByLabel('Password'), administrator.password)` in the walkthrough); `submitSignIn` keeps `fill` (research R3, FR-003)
- [ ] T008 [US1] Change `signIn` in `ui/e2e/administration.spec.ts` to start the observer before `submitSignIn`, assert the submission inside `test.step('sign-in submission')` and the session check inside `test.step('session check')` using the observer's messages instead of `waitForResponse` status assertions, and attach the attempt as JSON named `sign-in-attempt` to the test result (FR-001, FR-002); every existing caller keeps its expected session status and heading
- [ ] T009 [US1] In `src/platform/actions/test/action.yml`, add after the "Management Web UI end-to-end tests" step an `actions/upload-artifact@v7` step with `if: failure()`, `path: src/platform/src/Herberger.Platform.ManagementUi/e2e-results/`, `if-no-files-found: ignore`, `retention-days: 30` and the name `management-ui-e2e-failures-${{ github.run_id }}-${{ github.run_attempt }}-${{ github.job }}` from `contracts/failure-report.md`; update `src/platform/actions/test/README.md` to describe the artifact (FR-012)

**Checkpoint**: quickstart §1 and §2 pass; the full suite passes with the walkthrough still quarantined.

---

## Phase 4: User Story 3 - The related administration scenarios set up deterministically (Priority: P2)

**Goal**: The five related scenarios confirm their preconditions in `setup:` steps before their action under test, keeping every behavioral assertion (FR-008, FR-009).

**Independent Test**: Each scenario passes alone and in the full suite; the reporter maps a failed `setup: …` step to `category` `setup` with that step as `failingStep` (T015).

All five tasks edit `ui/e2e/administration.spec.ts`, so they run one after another. Use the preconditions in research R5.

- [ ] T010 [US3] Background-result dismissal (`dismissing background results continues at the next result and then the page heading`): wrap the explicit session (`stubAdministrator`) and the confirmation that the signed-in shell is shown before the first dismissal in `test.step('setup: administrator session shown')`
- [ ] T011 [US3] Staff Manager dialog return (`closing Staff Manager dialogs returns keyboard focus to the action that opened them` and the T431 draft check): confirm in `test.step('setup: whole name typed')` that the name field holds the whole typed name before submission
- [ ] T012 [US3] Media reflow at 320 CSS pixels (`keeps media confirmation, notices and background results readable and operable` in `reflow at 320 CSS pixels`): confirm in `test.step('setup: seeded video shown')` that the seeded video's row and Delete action are rendered before the reflow checks
- [ ] T013 [US3] Receipt focus with a frozen clock (`automatic receipt … preserves retry focus …`): confirm in `test.step('setup: receipt polling scheduled')` that the receipt request has been scheduled before the clock is advanced
- [ ] T014 [US3] Direct unknown-address entry (`direct entry to … starts keyboard navigation at the skip link` for the unknown address): confirm in `test.step('setup: page heading loaded')` that the document and its heading are loaded before the first Tab
- [ ] T015 [US3] Add to `ui/e2e/failure-reporter.spec.ts` cases that drive the reporter from T003 with synthetic failed results, without making any test of the default suite fail, and assert Failure report.category and Failure report.failingStep (`data-model.md`): a failed `test.step('setup: administrator session shown')` gives `setup` with that title; a failed `session check` step in a test other than the walkthrough gives `setup`; the same step in the walkthrough gives `behavior` (FR-009)

**Checkpoint**: The full suite passes; each of the five scenarios keeps all of its earlier assertions.

---

## Phase 5: User Story 2 - The keyboard-only administration walkthrough is reliable again (Priority: P1)

**Goal**: The walkthrough runs in the default suite again with real keyboard sign-in and focus checks, backed by recorded repetition evidence (FR-006, FR-010, SC-002, SC-003, SC-007).

**Independent Test**: quickstart.md §3 (only if a cause was found), §4, §5 and §6 pass.

- [ ] T016 [US2] In the walkthrough in `ui/e2e/administration.spec.ts`, start the sign-in observer before pressing Enter on Sign in, check the submission and session in `test.step('sign-in submission')` and `test.step('session check')` with the observer's messages, attach the attempt as `sign-in-attempt`, and keep the Members heading focus check (FR-001, FR-006)
- [ ] T017 [US2] In the same walkthrough, add a focus assertion after every keyboard step that lacks one (for example after `Send invitation` and `Create team`), without removing or weakening any existing assertion (FR-006, FR-007)
- [ ] T018 [US2] Create `specs/20261228-144758-deterministic-keyboard-regressions/evidence.md` with a "Repetition runs" table (run, command, commit, started, passed, failed, failure report) and a "Cause" section, following `data-model.md` Repetition evidence
- [ ] T019 [US2] Remove `test.fixme` and the `// Quarantined in #9 …` comment from the walkthrough in `ui/e2e/administration.spec.ts`, so it is a normal `test` (FR-010)
- [ ] T020 [US2] On the GitHub-hosted Linux runner, run quickstart §4 (`--repeat-each=10 --retries=0` for the walkthrough) and record each run in `evidence.md`; it meets SC-002 only with 10 consecutive passes on the same commit (research R6)
- [ ] T021 [US2] On the same runner, run quickstart §5 (the full suite with `--retries=0`) three times in a row and record each run in `evidence.md`, including that the five US3 scenarios passed in each run (SC-003, SC-006)
- [ ] T022 [US2] If any run in T020 or T021 failed: classify it from its failure report against research R4. Only when a cause is demonstrated, add a focused regression next to the affected scenario in `ui/e2e/administration.spec.ts` (or a Platform test for a product defect, FR-005) that fails on the current commit, fix the cause, record the regression and the before/after results in the "Cause" section of `evidence.md` (SC-001), then repeat T020 and T021 from zero. When a failure report does not demonstrate a cause, make no fix: record the failure and its report in the "Cause" section of `evidence.md`, restore `test.fixme` on the walkthrough with a comment naming this spec's GitHub issue, and stop implementation as blocked, leaving the spec open (clarification 4). Never raise a time limit, add retries or weaken an assertion (FR-007). If every run passed, record "No failure recurred; no cause found" in the "Cause" section (clarification 1)

**Checkpoint**: `evidence.md` shows 10 consecutive walkthrough passes and 3 consecutive full-suite passes on the final commit.

---

## Phase 6: Polish & Cross-Cutting Concerns

- [ ] T023 In `specs/20261221-210832-herberger-platform/plan.md`, replace the "Temporary testing exception (Principle VII, #9)" paragraph with a note that the walkthrough is back in the default suite, resolved by [Deterministic Keyboard Administration Regressions](../20261228-144758-deterministic-keyboard-regressions/spec.md) (FR-010, research R7)
- [ ] T024 Confirm FR-011 in `ui/e2e/administration.spec.ts`: the default suite contains at least one other scenario that signs in through the real sign-in path (`signIn`) and at least one keyboard focus scenario besides the walkthrough; record the scenario titles in `evidence.md`
- [ ] T025 Run quickstart.md §1 to §6 and the Management Web UI's lint and format checks (`npm run lint` in `ui/`: ESLint and Prettier), and fix any failure

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none
- **Foundational (Phase 2)**: after Setup; blocks all stories
- **US1 (Phase 3)**: after Foundational
- **US3 (Phase 4)**: after Foundational; T015 also needs T006's file
- **US2 (Phase 5)**: after US1 and US3; the repetitions (T020, T021) count only with the diagnostics and the setup steps in place (FR-010)
- **Polish (Phase 6)**: after US2

### Within Each Phase

- T002 and T003 are independent; T004 needs T003
- T005 and T006 are independent of each other; T007 and T008 edit the same file in order; T009 is independent of them
- T010 to T014 edit the same file in order
- T016 → T017 → T018 → T019 → T020 → T021 → T022 (T022 may send the work back to T020)

### Parallel Opportunities

- T002 with T003
- T005 with T006, and either with T009

---

## Parallel Example: User Story 1

```bash
Task: "Create ui/e2e/diagnostics.spec.ts with the four sign-in failure cases"
Task: "Create ui/e2e/failure-reporter.spec.ts for reporter output and redaction"
Task: "Upload e2e-results/ on failure in src/platform/actions/test/action.yml"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Phases 1 and 2
2. Phase 3 (US1): every sign-in failure is now diagnosable and kept for 30 days
3. Validate quickstart §1 and §2

### Incremental Delivery

1. US1: diagnostics
2. US3: setup steps for the five related scenarios
3. US2: observe the walkthrough, reinstate it and record the repetition evidence
4. Polish: resolve the Platform plan's exception and run the whole quickstart

---

## Notes

- No task may require a person (constitution VII); all repetition runs happen on the runner.
- Commit after each task.
