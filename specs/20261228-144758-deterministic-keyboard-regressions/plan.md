# Implementation Plan: Deterministic Keyboard Administration Regressions

**Branch**: `main` (no feature branch created) | **Date**: 2026-12-28 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/20261228-144758-deterministic-keyboard-regressions/spec.md`

## Summary

Make the Management Web UI's browser evidence for keyboard-only administration trustworthy. First,
sign-in diagnostics: every real sign-in in the browser suite records the outcome of the sign-in
submission and the following session check, including requests that get no response, and a
failed run keeps secret-free failure reports as a downloadable result for 30 days. Then the five
related scenarios confirm their setup in named `setup:` steps. Finally the walkthrough runs 10
times alone and the full suite 3 times on a GitHub-hosted Linux runner, with each run recorded;
a cause found on the way is demonstrated by a focused regression before it is fixed, and the
quarantine from #9 is removed when the runs pass (research R1 to R7).

## Technical Context

**Language/Version**: TypeScript (the Management Web UI's existing toolchain, Node LTS)

**Primary Dependencies**: Playwright 1.66 (`@playwright/test`), `@axe-core/playwright`; GitHub
Actions `actions/upload-artifact@v7` in the Platform block's test action

**Storage**: N/A (failure reports are files in the browser run's results, research R2)

**Testing**: Playwright browser suite (`npm run e2e`, one worker, one shared Platform stamp from
`e2e/global-setup.ts`); repetitions with `--repeat-each` and `--retries=0` (research R6)

**Target Platform**: GitHub-hosted Linux runner (`ubuntu-latest`), the same kind as the default
build (clarification 2)

**Project Type**: Test infrastructure of the Platform building block (`src/platform`)

**Performance Goals**: N/A; no user-facing latency changes. Repetitions must fit the agent job's
360-minute limit.

**Constraints**: No raised time limits, retries or weakened assertions (FR-007); no headers,
bodies, cookies, tokens or passwords in output (FR-003); no traces, screenshots or videos
(FR-012); no CI workflow changes (spec scope)

**Scale/Scope**: About 200 browser tests in `e2e/administration.spec.ts` and
`e2e/performance.spec.ts`; the walkthrough and five related scenarios change, plus shared helpers

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Status | How this plan complies |
|-----------|--------|------------------------|
| I. Component Boundaries | Pass | Only the Management Web UI's browser suite and the Platform block's test action change. Platform product code changes only for a proven defect (FR-005), inside the Platform. |
| II. Platform-Enforced Access | Pass | The walkthrough and the diagnostics exercise the real authenticated HTTPS sign-in; nothing bypasses access checks. Explicit sessions (`stubAdministrator`) stay limited to scenarios that do not test sign-in (FR-009). No secrets are added to source control. |
| III. Explicit Persistence and Deployment | Pass | No persistence, initialization or deployment change. |
| IV. Qualified Support Claims | Pass | No support claims change. |
| V. Reviewable Compliance | Pass | Affected components and verification are stated in the spec's Sources and Scope and in [quickstart.md](quickstart.md); repetition evidence is recorded in `evidence.md`. |
| VI. Code Quality | Pass | One observer and one reporter replace ad-hoc sign-in assertions; errors are surfaced with the failing step (no silent catch). The existing lint and format checks apply. |
| VII. Testing Standards | Pass | Diagnostics have their own tests (quickstart §1); a found cause gets a focused regression first (FR-004); the quarantine is removed under its tracked issue #9 (FR-010); all checks are automated, including the repetition evidence. |
| VIII. User Experience Consistency | Pass | Keyboard operability and focus checks are restored to the default suite; no UI change. |
| IX. Performance Requirements | Pass | No user-facing flow changes. |
| Architecture Constraints | Pass | Test behavior stays in the block's own `src/platform/actions/test` (building-block rule). |

Post-design re-check: unchanged, all pass. No Complexity Tracking entries.

## Project Structure

### Documentation (this feature)

```text
specs/20261228-144758-deterministic-keyboard-regressions/
├── plan.md              # This file
├── research.md          # Phase 0: decisions R1 to R7
├── data-model.md        # Phase 1: sign-in attempt, failure report, quarantine exception, evidence
├── quickstart.md        # Phase 1: automated validation guide
├── contracts/
│   └── failure-report.md  # Failure report format and messages
├── evidence.md          # Written during implementation: repetition runs (research R6)
└── tasks.md             # Phase 2 (/speckit-tasks)
```

### Source Code (repository root)

```text
src/platform/
├── actions/test/action.yml                 # Upload e2e-results/ on failure, 30 days (R2)
└── src/Herberger.Platform.ManagementUi/
    ├── playwright.config.ts                # Add the failure reporter next to the list reporter (R2)
    └── e2e/
        ├── sign-in-observer.ts             # New: observes submission and session check (R1)
        ├── failure-reporter.ts             # New: writes e2e-results/failures.json, redacts (R2, R3)
        ├── failure-reporter.spec.ts        # New: reporter output, no-failure case, redaction, category (SC-005, FR-009)
        ├── diagnostics.spec.ts             # New: forces the four failure cases (SC-004, SC-005)
        └── administration.spec.ts          # signIn uses the observer; keyboardFillSecret (R3);
                                            # setup: steps in five scenarios (R5); walkthrough
                                            # observed, then reinstated (R7)

specs/20261221-210832-herberger-platform/
└── plan.md                                 # "Temporary testing exception" marked resolved (R7)
```

**Structure Decision**: All code changes stay in the Platform building block: its browser suite
under `src/platform/src/Herberger.Platform.ManagementUi/e2e/` and its test action. The only other
change is the Herberger Platform plan's exception paragraph, resolved under FR-010.

## Delivery order

1. Diagnostics (US1): observer, secret-safe fill, failure messages, reporter, artifact upload, and
   `diagnostics.spec.ts`. These are the prerequisite for diagnosing anything else.
2. Related scenarios (US3): `setup:` steps for the five scenarios.
3. Walkthrough (US2): observe the walkthrough's sign-in, run the repetitions, classify any failure
   (research R4), fix only a demonstrated cause, then reinstate and record the evidence.

## Open questions

None. The spec's clarifications settle the definition of done, the evidence environment and
failure-report retention.

## Complexity Tracking

No violations.
