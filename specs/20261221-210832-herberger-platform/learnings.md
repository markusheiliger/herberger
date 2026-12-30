# Learnings: Herberger Platform

Kept by `/speckit-converge` (preset `learnings`). It records what converge rounds decided and the
questions the spec leaves open. It is never a source of requirements: tasks trace to `spec.md`,
`plan.md`, the contracts, the constitution or an original task, never to this file.

## Settled themes


### Action feedback must survive overlapping or superseded work
- **Rule**: Give each submitted Management action timely pending feedback and an attributable visible final result even if a filter, draft, page, or row action changes while it is outstanding.
- **Sources**: Constitution VIII, Constitution IX, FR-016, US2/AC5, SC-006, T068 and plan: R18 asynchronous feedback.
- **Occurrences**: The shared pager discards a superseded first-page completion and can announce old Load more failures over a new list; the Staff Manager clipboard has no pending state; Members shares one busy flag across overlapping row actions. (src/platform/src/Herberger.Platform.ManagementUi/src/components/usePagedList.ts, src/platform/src/Herberger.Platform.ManagementUi/src/components/DataTable.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/components/useAction.ts, src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx, src/platform/src/Herberger.Platform.ManagementUi/e2e/performance.spec.ts).
- **Tasks**: T132
- **Further occurrences (Phase 12)**: `Notices.tsx` holds one success and one error slot and clears the other slot on each completion. Member row actions and superseded list requests share this sink, so a co-settling action can lose its final result. `StaffManagers.tsx` shows every settlement check as busy when one is submitted.
- **Follow-up task**: T140
- **Further occurrences (Phase 13)**: `AppShell.tsx` clears the active session, but only protected routes in `routes.tsx` supply a visible signed-out destination. The unknown-route fallback and public recovery/invitation routes stay put without final feedback or replacement focus when the sign-out control disappears. The existing unknown-route case in `e2e/administration.spec.ts` asserts only that navigation disappears.
- **Follow-up task**: T144


### User-facing failures must say what to do next
- **Rule**: Add safe, caller-appropriate recovery guidance to Platform-authored problem details in Staff Manager claim/release, Staff job completion and ended-attempt replies, Management duplicate Staff Manager registration and nonfailed email retry, and shared authentication denials.
- **Sources**: Constitution VIII, FR-017 and contracts/http-conventions.md Errors.
- **Occurrences**: Missing next steps in Staff claim/release and outcome errors, duplicate Manager registration, and nonfailed email retry; the shared unauthenticated denial tells programmatic Staff callers to sign in. (src/platform/src/Herberger.Platform.Api/Staff/ManagerEndpoints.cs, src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs, src/platform/src/Herberger.Platform.Api/Management/StaffManagersEndpoints.cs, src/platform/src/Herberger.Platform.Api/Management/EmailDeliveriesEndpoints.cs, src/platform/src/Herberger.Platform.Api/Authorization/DenialResultHandler.cs, src/platform/tests/unit/Herberger.Platform.UnitTests/Http/ProblemMappingTests.cs).
- **Tasks**: T133


### Authorization denials reach the administrator audit
- **Rule**: Route endpoint-authored access denials through the existing Access Denial audit without changing external denials; cover Staff claim release and ended attempts, Client token and refresh rejection, and Management sign-in rejection.
- **Sources**: FR-005, T029 and contracts/http-conventions.md Errors.
- **Occurrences**: Some endpoint-authored denials do not use the shared audit recorder: Staff claim release and ended-attempt replies, and rejected credentials in Client token/refresh and Management sign-in handlers. (src/platform/src/Herberger.Platform.Api/Staff/ManagerEndpoints.cs, src/platform/src/Herberger.Platform.Api/Staff/JobEndpoints.cs, src/platform/src/Herberger.Platform.Api/Client/AuthEndpoints.cs, src/platform/src/Herberger.Platform.Api/Management/AuthEndpoints.cs, src/platform/src/Herberger.Platform.Api/Authorization/AccessDenialRecorder.cs, src/platform/tests/integration/Herberger.Platform.IntegrationTests/Authorization/AccessDenialRecordingTests.cs).
- **Tasks**: T134


### The default keyboard walkthrough covers all administrative tasks
- **Rule**: Extend the default keyboard-only Playwright walkthrough beyond the existing invite/assign/archive/revoke path to all remaining administration tasks.
- **Sources**: SC-007, FR-015, T059 and plan: R18 keyboard coverage.
- **Occurrences**: The default keyboard walkthrough stops at sign-in, invitation, team creation/assignment/archive and revocation; it does not exercise other administrative workflows. (src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts, src/platform/src/Herberger.Platform.ManagementUi/e2e/global-setup.ts, src/platform/src/Herberger.Platform.ManagementUi/playwright.config.ts, src/platform/src/Herberger.Platform.ManagementUi/src/routes.tsx).
- **Tasks**: T135


### A lost response is reconciled against exactly the submitted operation
- **Rule**: Reconcile an ambiguous Management mutation against the exact record or operation receipt, not by reloading a collection or replaying the write.
- **Sources**: T068 and plan: R18 exact-record recovery.
- **Occurrences**: Creation and email retry have exact reads, but row changes, team edits/archives, Manager revocation, notification settings and media deletion still report the transport result or reload a collection without reconciling the submitted target. (src/platform/src/Herberger.Platform.ManagementUi/src/operations/useCreation.ts, src/platform/src/Herberger.Platform.ManagementUi/src/pages/Members.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/Teams.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/Settings.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/Media.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/EmailDeliveries.tsx, src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts).
- **Tasks**: T136


### Focus follows a status control that is replaced by its result
- **Rule**: Move keyboard focus to the result when the Staff Manager settlement check replaces its control on completion.
- **Sources**: FR-015, T068 and plan: R18 focus after status checks.
- **Occurrences**: StaffManagers.tsx removes Check settlement on completed without moving focus to the displayed settlement result; creation recovery and email receipts have explicit result focus. (src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/components/CreationRecovery.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/EmailDeliveries.tsx, src/platform/src/Herberger.Platform.ManagementUi/e2e/administration.spec.ts).
- **Tasks**: T137
- **Further occurrences (Phase 12)**: `DataTable.tsx` and the Teams coach picker remove the focused next-page or retry control on the last successful page without transferring focus to the result; `useListRetryFocus.ts` covers first-page retries only.
- **Follow-up task**: T141


### Restart qualification includes analyses at every stage
- **Rule**: Extend WorkflowRecoveryTests.cs to include analyses at every persisted stage before a restart, including a normally claimed render and terminal failed and withdrawn analyses.
- **Sources**: SC-004 and plan: workflow recovery budget.
- **Occurrences**: WorkflowRecoveryTests.cs restarts waiting, detecting and completed analyses; it separately simulates a rendering checkpoint, but has no failed or withdrawn cases in a restart, and the Compose case exercises a claimed job. (src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/WorkflowRecoveryTests.cs, src/platform/tests/integration/Herberger.Platform.IntegrationTests/Deployment/ComposeStampSmokeTests.cs, src/platform/tests/integration/Herberger.Platform.IntegrationTests/Processing/AnalysisWorkflowTests.cs, src/platform/src/Herberger.Platform.Processing/Recovery/StartupReconciler.cs).
- **Tasks**: T138


### Staff Manager terminology describes software, not hardware
- **Rule**: Align the Management Staff Managers introduction with the canonical description: a contributor runs a Staff Manager program that claims jobs, and Staff Containers do the work.
- **Sources**: FR-015 and contracts/management-api.md UI behavior requirements.
- **Occurrences**: The introduction in StaffManagers.tsx calls Staff Managers computers that run jobs, whereas the canonical glossary defines the Staff Manager as the contributor's program that claims jobs. (src/platform/src/Herberger.Platform.ManagementUi/src/pages/StaffManagers.tsx, src/platform/src/Herberger.Platform.ManagementUi/src/pages/__tests__/StaffManagers.test.tsx, docs/ux-conventions.md, src/shared/platform-api/staff.v1.openapi.yaml).
- **Tasks**: T139
- **Further occurrences (Phase 12)**: The `StaffManagers.tsx` introduction says Managers see only work they have claimed. `ManagerEndpoints.cs` exposes limited metadata for available jobs before a claim; scoped input access belongs to the Staff Container.
- **Follow-up task**: T143


### The default timing gate must be deterministic and enforce its budgets
- **Rule**: Control overlapping request order in the Playwright regression and keep the real acknowledgment and completion budgets enforced without retries or quarantine.
- **Sources**: Constitution VII, SC-006, T060 and T131.
- **Occurrences**: `e2e/performance.spec.ts` does not wait for the intercepted queued request to arrive before switching filters. In the default suite, the sent reload showed a network error and the superseded queued operation did not produce a recorded final timing.
- **Tasks**: T142

## Open spec decisions


### OD1: Design drift: contracts/management-api.md
- **Quality word**: consistent contract documentation
- **Relates to**: FR-002, FR-003 and the Management account-flow contract
- **Question**: Should the introductory session rule explicitly name the deliberately settled sign-out exception? Recommended: correct the document by requesting changes in the pull request review, so it becomes a Review fixes task; keep the code unchanged.
- **Evidence**: The introductory session rule omits sign-out from its exceptions. The Account flows table and the deliberately settled R17/T065 behavior exempt `POST /auth/sign-out` from both session and antiforgery; `Management/AuthEndpoints.cs` and `MembersEndpointsTests.cs` implement and verify the unconditional `204`.
- **Recommended**: `/answer Sign-out is deliberately exempt from session and antiforgery (R17/T065); the Account flows table states it, and the introduction's omission is accepted.`

## Round log

- 2026-12-28 · Phase 11 · gaps 8 · settled 0 · new open decisions 1
- 2026-12-29 · Phase 12 · gaps 4 · settled 5 · new open decisions 0
- 2026-12-29 · Phase 13 · gaps 1 · settled 4 · new open decisions 0
