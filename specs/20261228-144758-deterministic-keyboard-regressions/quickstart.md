# Quickstart: Deterministic Keyboard Administration Regressions

Validation guide for this feature. Every check is automated (constitution Principle VII); none
needs a person. Run commands from `src/platform/src/Herberger.Platform.ManagementUi` after the
Platform block is prepared and built (`src/platform/actions/prepare`, `build`), on a GitHub-hosted
Linux runner for the repetition evidence (research R6).

## 1. Diagnostics report each sign-in failure case

```bash
npx playwright test e2e/diagnostics.spec.ts --retries=0
```

Expected: passes. It forces the four sign-in failure cases (submission rejected, submission
without response, session check without a session, session check without response) and checks
that each report names the failing step and outcome as listed in
[contracts/failure-report.md](contracts/failure-report.md), and that no seeded password, cookie or
token value appears (SC-004, SC-005).

## 2. A failed run keeps its failure reports

```bash
npx playwright test e2e/failure-reporter.spec.ts --retries=0
```

Expected: passes. It feeds the reporter one failed and one passed test and checks that
`e2e-results/failures.json` matches [contracts/failure-report.md](contracts/failure-report.md)
with only the failed test, that a run without failures writes no file, and that seeded passwords
and cookie values are redacted. `src/platform/actions/test/action.yml` uploads `e2e-results/`
only on failure (`if: failure()`), with `retention-days: 30` and the artifact name from the
contract (FR-012, SC-005).

## 3. Focused regression for a found cause

Only when a cause was found (research R4): run the regression named in `evidence.md` on the
commit before the fix (expected: fails) and on the fix (expected: passes) (SC-001).

## 4. Walkthrough repetitions

```bash
npx playwright test -g "an administrator signs in, invites, assigns, revokes and archives using only the keyboard" --repeat-each=10 --retries=0
```

Expected: 10 passed, 0 failed, the walkthrough is not marked `fixme` (SC-002).

## 5. Full suite repetitions

```bash
npx playwright test --retries=0   # three times in a row
```

Expected: every run passes, with no quarantined or skipped scenarios, and the five related
scenarios pass in each run (SC-003, SC-006).

## 6. Evidence is recorded

Open `specs/20261228-144758-deterministic-keyboard-regressions/evidence.md`.

Expected: one row per run from steps 4 and 5 with command, commit, start time, passed and failed
counts; consecutive passing rows meet SC-002 and SC-003 (SC-007).
