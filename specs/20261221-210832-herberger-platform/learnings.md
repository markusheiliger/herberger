# Learnings: Herberger Platform

Kept by `/speckit-converge` (preset `learnings`). It records what converge rounds decided and the
questions the spec leaves open. It is never a source of requirements: tasks trace to `spec.md`,
`plan.md`, the contracts, the constitution or an original task, never to this file.

## Settled themes

### Keyboard-only and axe coverage of Management
- **Rule**: Run all administrative actions by keyboard and scan each Management page with axe in the deterministic default suite.
- **Sources**: Constitution VIII, FR-015, US2/AC6, SC-007, Management API UI behavior requirements, T059.
- **Occurrences**: `e2e/administration.spec.ts` covers video deletion but not standalone artifact deletion; activation and recovery only appear as scan entries, not completed keyboard workflows; the usable account forms, not-found view and session-unavailable view lack axe checks.
- **Later occurrences**: `e2e/administration.spec.ts` now covers the original cleanup and account flows, but does not complete settlement and email receipt follow-up, Staff Manager secret copy, diagnostic pagination, or manual creation/registration recovery by keyboard.
- **Tasks**: T132, T138, T141
- **Later occurrences**: The keyboard suite now exercises Staff Manager diagnostics paging and recovery, but it selects an eligible coach from the first page in `e2e/administration.spec.ts`; `Teams.test.tsx` exercises a later page by mouse. Standalone paged administration is not exercised by keyboard.
- **Later occurrence (T149)**: Real cursor paging is now exercised by keyboard. The Access denials case in `e2e/administration.spec.ts` does not assert any loaded audit entry; `DataTable.tsx` shows the expected table while loading and `e2e/global-setup.ts` seeds no known denial. The general axe scan starts at heading focus instead of waiting for the expected settled view of each paged route.

### Measured Management action feedback
- **Rule**: Every asynchronous administrative action must acknowledge within 100 ms; 95% finish within one second and longer operations show progress and a final result.
- **Sources**: Constitution IX, FR-016, US2/AC5, SC-006, Management API UI behavior requirements.
- **Occurrences**: `e2e/performance.spec.ts` measures sign-in, session check, invite, revoke, assignment, archive, a paged read and a filter. It omits sign-out, activation and recovery; member access and reinvite; team creation and rename; Staff Manager registration, revocation and diagnostics; media removal, email retry and settings. Background completion is not measured there.
- **Later occurrences**: `e2e/performance.spec.ts` expanded the main walkthrough but omits clipboard, manual recovery, receipt rechecks and attempt diagnostic paging. `src/pages/StaffManagers.tsx` awaits clipboard access without pending feedback.
- **Tasks**: T133, T137, T140, T143, T144
- **Later occurrences**: `e2e/performance.spec.ts` now measures the prior recovery and diagnostic paths. It does not measure initial candidate loading and paging in the coach editor, first-page completion on navigation to administrative lists, ordinary successful list paging, Staff Manager `Start over`, or sign-out from the No permission view.
- **Later occurrences**: Those timing samples are now present. In `StaffManagers.tsx`, the enabled `View log` and `History` controls do not start a new read when the same attempt and view are selected after a failed first read. `e2e/administration.spec.ts` switches views before retrying and `e2e/performance.spec.ts` does not measure a direct retry of either read.
- **Later occurrences**: Both first-read failures now retry from the same control, with keyboard and timing regressions. After a successful read both controls in `src/pages/StaffManagers.tsx` still appear actionable, but selecting the displayed log or history returns before any acknowledgement. Neither `e2e/administration.spec.ts` nor `e2e/performance.spec.ts` checks this state.
- **Later occurrences (T145)**: Staff Manager diagnostics now mark the displayed view as current and non-actionable. In `src/pages/Members.tsx` and `src/pages/EmailDeliveries.tsx`, the shared pending state still discards enabled actions on other rows: grant administrator access, invite again, and retry a delivery. The timing suite exercises one row at a time.

### Deterministic default browser checks
- **Rule**: Keep the automated browser checks deterministic and enabled; diagnose fixture or runtime failures instead of hiding them with retries.
- **Sources**: Constitution VII, T131.
- **Occurrences**: `e2e/administration.spec.ts` (“every page has no WCAG 2.2 AA violations”) reached “Session unavailable” on direct entry to Settings before the axe scan in the full suite, then passed three isolated repetitions. The original error context did not identify the failed request’s status or transport error.
- **Later occurrences**: The direct Settings scan passed on four fresh runs, but the default suite is intermittent: in two back-to-back pairs of fresh runs, the second run of each failed in `e2e/performance.spec.ts` with settlement still pending at the five-second assertion deadline, while the first run of each pair passed. `ManagerRevocationSettlement.cs` sweeps every five seconds. The email dispatcher polling override is now bound and covered by `EmailConfigurationTests.cs`.
- **Tasks**: T134, T136
- **Later occurrence (T146)**: In `e2e/administration.spec.ts`, the full keyboard walkthrough reached the Staff Manager settlement poll but hit the 60-second overall test deadline with settlement still pending, before the poll could finish or the subsequent email and settings steps could run. The other nine browser tests passed, and the same walkthrough passed in 19.8 seconds on a fresh stamp when run separately. The poll budget in `e2e/background-work.ts` cannot protect follow-up checks from time already consumed by the walkthrough.
- **Later occurrence (T148)**: All 15 administration cases passed in the default suite, including the separate settlement, cleanup and email cases. `e2e/performance.spec.ts` stopped at "open video removal" after artifact cleanup: Media showed "The Platform could not be reached" and no delete control. The error context did not retain the status or transport cause of the failed list read, and the run never reached the timing assertions. The timing case passed when run alone on a fresh stamp.

### Restart recovery covers every analysis stage
- **Rule**: Preserve each analysis stage and retained results across readiness after restart, and demonstrate continuing work within one minute.
- **Sources**: SC-004, plan.md Performance Goals.
- **Occurrences**: `WorkflowRecoveryTests.cs` verifies waiting, detecting and completed survive. Its render replay exercises a transition to failed, not preservation of analyses already rendering, failed or withdrawn; `ComposeStampSmokeTests.cs` covers a detection claim and a completed analysis.
- **Tasks**: T135

### Assertive failure feedback inside the active modal
- **Rule**: A failed action that leaves a modal open must expose its final error in that dialog's active accessibility scope, with an assertive announcement and a usable next action.
- **Sources**: Constitution VIII, FR-015, FR-016, T059, T068.
- **Occurrences**: `src/pages/Teams.tsx` leaves rename and coach assignment modals open for non-field errors while `src/components/Notices.tsx` announces in the inert page behind the dialog; `src/pages/StaffManagers.tsx` renders log, initial history and later history failures as unannounced text inside the dialog.
- **Tasks**: T139, T142
- **Later occurrences**: The prior non-field and diagnostic errors now have dialog-local alerts. `Teams.tsx` still suppresses the generic alert for rename field and conflict errors and `memberIds` errors without an assertive replacement; `TextField.tsx` associates the rename error with its input but does not announce it. `StaffManagers.tsx` announces a rejected clipboard write in a polite region.

### Standalone Platform checks provision their test prerequisites
- **Rule**: The Platform block actions provision the test prerequisites needed on a clean runner; workflows invoke the block actions without Platform-specific setup.
- **Sources**: Constitution Development Workflow and Quality Gates, plan.md automated checks, T011, T012, T131.
- **Occurrences**: `src/platform/actions/{prepare,build,test}/action.yml` do not set up trusted Aspire development HTTPS. `AppHostSmokeTests.cs` observes Vite serving HTTP and the HTTPS readiness check times out. Setting up trust in an isolated temporary home made the same smoke test pass without a code change.
- **Tasks**: T147

### Announced outcomes for Management lists
- **Rule**: Expose final list status, including empty results and errors, to assistive technology without requiring a focus change. Announce failures assertively.
- **Sources**: Constitution VIII, FR-015, US2/AC6, SC-007, Management API UI accessibility requirements, T059, T068.
- **Occurrences**: `src/components/DataTable.tsx` removes its polite live region on an empty result, including after filtering in `src/pages/Analyses.tsx` and `src/pages/EmailDeliveries.tsx`. The same shared table inserts already-populated `aria-live` regions on first-page and later-page errors. This applies to page tables, coach candidates, and Staff Manager attempts.
- **Tasks**: T150

## Open spec decisions

## Round log

- 2026-12-31 · Phase 11 · gaps 4 · settled 0 · new open decisions 0
- 2026-12-31 · Phase 12 · gaps 3 · settled 2 · new open decisions 0
- 2026-12-31 · Phase 13 · gaps 3 · settled 1 · new open decisions 0
- 2026-12-31 · Phase 14 · gaps 2 · settled 3 · new open decisions 0
- 2026-12-31 · Phase 15 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-31 · Phase 16 · gaps 1 · settled 1 · new open decisions 0
- 2026-12-31 · Phase 17 · gaps 2 · settled 1 · new open decisions 0
- 2026-12-31 · Phase 18 · gaps 2 · settled 2 · new open decisions 0
- 2026-12-31 · Phase 19 · gaps 1 · settled 2 · new open decisions 0
