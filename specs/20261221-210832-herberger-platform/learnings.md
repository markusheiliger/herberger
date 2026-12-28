# Learnings: Herberger Platform

Kept by `/speckit-converge` (preset `learnings`). It records what converge rounds decided and the
questions the spec leaves open. It is never a source of requirements: tasks trace to `spec.md`,
`plan.md`, the contracts, the constitution or an original task, never to this file.

## Settled themes

### Private media intake diagnostics

- **Rule**: Presigned source destinations and private object keys stay out of exported HTTP diagnostics, including traces; operators still receive safe retry diagnostics.
- **Sources**: Constitution II, FR-022/037, plan: private media
- **Tasks**: T366

### Confirmation of multipart cleanup

- **Rule**: Durable multipart cleanup finishes only after confirmed abort or confirmed absence of the upload; a bucket outage is not confirmation.
- **Sources**: FR-019, interrupted-upload edge case, `contracts/http-conventions.md`: Multipart uploads
- **Tasks**: T367

### Private S3 SDK diagnostics

- **Rule**: Ordinary SDK operations must keep private S3 object paths out of exported diagnostics, not just strip presigned query strings. Keep safe operation and failure context.
- **Sources**: Constitution II, FR-022/037, plan: private media
- **Tasks**: T368

### Object-store failure messages

- **Rule**: Diagnostics for object-store failures must use safe operation and failure context, not raw exceptions that can contain private keys or destinations. Keep durable retry and cancellation behavior.
- **Sources**: Constitution II, FR-022/037, plan: private media
- **Tasks**: T369, T371, T372, T373
- **Occurrences**: `AbandonedUploadCleanup` (closed sessions and uncommitted upload creations, including fallback failures), `MediaCleanupService` (object deletion), `FinishIntakeStep` (rendition write), `MediaInspector` → `InspectVideoStep` (Matroska prefix, legacy QuickTime atom header and movie payload), `InitializeCommand` (private-bucket bootstrap result, logs and stderr), `UploadSessionService` (multipart creation, part write and completion reconciliation), `JobEndpoints.DescribeAsync` (fallback input metadata), `DependencyReadinessProbe` (HTTP request and `ReadinessWatcher`), and `ObjectStore.GetPresignedReadUrlAsync` (media forwarding, intake inspection and rendition preparation).

### Media protocol errors

- **Rule**: Failed media GET preconditions and unsatisfiable ranges use Platform-authored problem documents without changing the HTTP statuses or required headers. HEAD remains bodyless; upstream error bodies never leave the Platform.
- **Sources**: `contracts/http-conventions.md` (Errors and Media reads), FR-017/023/041, SC-009
- **Tasks**: T370
- **Additional task and occurrences (T467)**: `research.md` R13 omits the bodyless HEAD exception. R6 and the HTTP conventions already describe it; `HeadProblemDetailsWriter.cs` and `MediaReadForwarder.cs` enforce it, and `MediaHeadContract.cs` verifies the Client video, Client artifact and Staff input paths.

### Actionable API error details

- **Rule**: A user-facing API error must explain the failure and give a next step its caller can take, without weakening the existing denial or disclosure rules.
- **Sources**: Constitution VIII, FR-017, `contracts/http-conventions.md`: Errors, T028
- **Tasks**: T374
- **Occurrences**: `DenialResultHandler` (Staff Manager and job challenges, write-time inactive job claim), `ManagerEndpoints` (missing job claim, unknown or foreign claim release), `JobEndpoints` (wrong artifact kind), `EmailDeliveriesEndpoints` (non-failed delivery retry), and `Member.Reinvite` → `MembersEndpoints` (member still has access).
- **Additional task and occurrences (T432)**: `Herberger.Platform.Domain/Media/MediaAcceptance.cs` rounds the configured duration to one decimal in hours, and `Herberger.Platform.Api/Uploads/UploadSessionService.cs` rounds the effective upload limit to one decimal in GiB; 90 seconds becomes 0 hours and 1000 bytes becomes 0 GiB. The shared upload message also tells Staff to split its artifact, although the Staff outcome contract requires exactly one. Report the actual bound and a next step applicable to the caller.
- **Additional task and occurrences (T442)**: Management `api/client.ts` drops the safe `ProblemMapping` title when the detail contains only a next step. Generic form and field feedback (`useAction.ts`), list and dialog errors (`DataTable.tsx`, `Teams.tsx`), operation results (`BackgroundOperations.tsx`) and direct member errors (`Members.tsx`) must retain both parts when needed, without repeating self-contained copy or exposing diagnostics.

### Validation problem error maps

- **Rule**: Every `400 validation-failed` problem includes a user-safe, nonempty `errors` map; unrelated problem types do not require that map.
- **Sources**: `contracts/http-conventions.md`: Errors, FR-017/041, SC-009, T028
- **Tasks**: T375
- **Occurrences**: `ProblemMapping.Customize` (framework request binding through status-code pages; Client notification settings, Management team creation, Staff progress), `ProblemMapping.FromError` (domain-validation mapping), and the Client, Staff, and Management OpenAPI problem schemas.

### Initial coach-assignment editor timing

- **Rule**: Measure the initial Edit coaches action from activation to its own visible pending feedback and to usable choices, an explicit empty result, or an actionable error. Timings for retries, pagination and saves do not cover opening the editor.
- **Sources**: Constitution IX, FR-016, US2/AC5, SC-006, plan: Responsiveness
- **Tasks**: T376
- **Occurrences**: Management UI `src/pages/Teams.tsx` (`CoachesDialog` initial assigned-coach read and `CoachesForm` first eligible-member page), and `e2e/performance.spec.ts` (timing gate).

### Paged administration read timing

- **Rule**: Time user-triggered paged reads from activation to their own visible pending state and to fresh results, an explicit empty state, or actionable failure. A fast result does not establish that pending feedback appeared, and an acknowledgement check alone does not establish the completion budget.
- **Sources**: Constitution IX, FR-016, US2/AC5, SC-006, `contracts/management-api.md`: Responsiveness
- **Tasks**: T377, T379
- **Occurrences**: Management UI `e2e/performance.spec.ts` (job history opening, Processing stage changes, shared table continuation, and coach-picker continuation), `src/pages/StaffManagers.tsx` (`AttemptsDialog`), `src/pages/Analyses.tsx` (stage filter), `src/components/{DataTable,PageContinuation}.tsx` (shared pagination), and `src/pages/Teams.tsx` (eligible-member pagination).
- **Additional occurrences**: The initial Processing list read initiated by in-page navigation from `src/pages/Media.tsx` and `src/pages/AnalysisDetails.tsx`; the main-navigation measurement does not exercise either origin.
- **Additional task and occurrences**: T383 covers the first list read reached from `src/pages/SignIn.tsx` after ordinary sign-in, unconfirmed sign-in resolution or manual session-check retry. `src/routes.tsx` sends the administrator to Members by default or returns to the originally requested Members, Teams, Media, Processing, Staff Managers, Email deliveries or Access denials list. `e2e/performance.spec.ts` measured the heading in sign-in cases and exercised these lists separately from already-authenticated navigation.
- **Additional task and occurrences**: T384 covers resumed reads after an initially unavailable session check on a protected route or `/sign-in`, and after a retry of an unavailable check following unconfirmed sign-out (`src/routes.tsx`, `src/pages/SignIn.tsx`, `src/session.tsx`). The sign-in timing matrix starts signed out; the sign-out recovery timings stop at authorization or session notices without restoring an administrator's list. The same session recovery paths can restore Settings from the session response without a separate read.

### Ordinary asynchronous submission timing

- **Rule**: Measure an ordinary asynchronous submission's own visible pending feedback separately from its fresh final result. A fast result, a reconciliation check or an explicit resubmission does not establish that the original action acknowledged input on time.
- **Sources**: Constitution IX, FR-016, US2/AC5, SC-006, `contracts/management-api.md`: Responsiveness, T060
- **Tasks**: T378
- **Occurrences**: Management UI `e2e/performance.spec.ts` (`management actions` timing matrix and `measure` result fallback); ordinary submissions in `src/pages/{SignIn,PasswordForm,Recovery,Members,Teams,StaffManagers,Media,Analyses,EmailDeliveries}.tsx` and `src/components/{SignOutButton,BackgroundOperations}.tsx`. The strict coverage for unconfirmed session actions, Settings saves, paged reads, reconciliation and resubmissions is separate.
- **Additional task and occurrences**: T386 covers untimed initial unconfirmed submissions. `e2e/performance.spec.ts` triggers invitation, team creation and Staff Manager registration through `src/components/useCreation.ts`, member access changes, team changes, list-row Manager revocation and Settings saves, and video/artifact deletion and email retry to set up timed checks or retries, without measuring the original unconfirmed result. `src/pages/PasswordForm.tsx` also has an unconfirmed branch for invitation activation and password reset; the timing matrix measures confirmed success.
- **Additional task and occurrences**: T413 covers the rejected and stalled clipboard write in `src/pages/StaffManagers.tsx` (`SecretDialog`), the Management UI's only clipboard write. `e2e/performance.spec.ts` measures a successful copy; `src/pages/__tests__/StaffManagers.test.tsx` checks the rejection and timeout messages without measuring browser feedback.
- **Additional task and occurrences**: T414 covers an absent Clipboard API and a synchronous `writeText` failure in the same `SecretDialog`. The pending and failure updates then run in the same React event batch; a second identical failure can leave the existing alert unchanged. The delayed rejection in `e2e/performance.spec.ts` lets pending feedback render before throwing and does not exercise either occurrence.
- **Additional task and occurrences**: T415 covers immediate success in the same `SecretDialog`. With an already-resolved clipboard promise, Chromium observed only `Copied.` from the first animation frame on all three attempts; the success branch bypasses the paint wait used on rejection. The real-clipboard timing case in `e2e/performance.spec.ts` artificially delays `writeText`, so it does not verify this path.

### Session-check entry timing

- **Rule**: A user-triggered session check must show its own pending feedback and be measured through the usable prompt, actionable denial or failure, or fresh protected result it produces. Do not count an early credential form, a heading or time spent entering credentials.
- **Sources**: Constitution VIII/IX, FR-016, US2/AC5, SC-006, `contracts/management-api.md`: Responsiveness
- **Tasks**: T385
- **Occurrences**: The shared `src/components/AccessDeniedNotice.tsx` link reloads `/sign-in`, where `src/pages/SignIn.tsx` shows the form while `src/session.tsx` checks the session. `src/routes.tsx` can also return successful sign-in and session-check retries to `src/pages/Settings.tsx`, which uses the preference from the session response. `e2e/performance.spec.ts` times these sign-in paths to lists and analysis details, and different recovery paths to Settings, but not these entries.
- **Additional task and occurrences**: T401 covers `src/routes.tsx` (`NotFound` through `SessionUnavailable`, on initial failure or following unconfirmed sign-out). `src/App.test.tsx` confirms that focus returns to the unchanged heading when sign-in guidance appears; the changed guidance is not announced. `e2e/performance.spec.ts` covers protected routes and sign-in recovery, not this retry.
- **Additional task and occurrences (T457)**: The full browser run's **Sign in again** fixture in `e2e/performance.spec.ts` timed out awaiting the 403 result marker and measured 113.6 ms from link activation to the 503 pending state. The go-through-reload fixture shares its document observer and `/me` setup across 401, 403, 503 and 200 outcomes. All four passed in a focused rerun. Neither the timeout nor the single over-budget acknowledgement identifies the cause.

### Analysis-details read timing

- **Rule**: Measure user-triggered analysis-details reads from activation to their own visible pending state and fresh result. The already-signed-in link and an initial-load retry do not cover the signed-out link, sign-in continuation, or retry of a failed refresh when details are already visible. Do not include credential entry in either timing sample.
- **Sources**: Constitution IX, FR-016, US2/AC5, SC-006, `contracts/management-api.md`: Responsiveness
- **Tasks**: T380
- **Occurrences**: Management UI `src/routes.tsx` (session check and redirect when opening the email link while signed out), `src/pages/SignIn.tsx` (submit and return to the protected analysis), `src/pages/AnalysisDetails.tsx` (first read after sign-in and manual retry of a failed live refresh), and `e2e/performance.spec.ts` (timing gate).
- **Additional task and occurrences**: T384 also covers the first analysis-details read after recovery through `src/routes.tsx` or through an unconfirmed sign-in in `src/pages/SignIn.tsx`. The email-link timings exercise ordinary sign-in and the initial unavailable prompt, but not the continuation from either recovery path.

### Compose memory under concurrent media and Staff load

- **Rule**: Verify the 1 GiB Platform memory budget on a Compose stamp while two Platform media-tool processes and ten registered Staff Managers are active concurrently. A peak from a lighter workload does not establish this budget.
- **Sources**: Constitution IX, plan: Performance Goals and Constraints, research R16, T123
- **Tasks**: T381
- **Occurrences**: `src/platform/actions/test/performance.sh` (cgroup memory, OOM and restart gate); `src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/{management-ui,media-range}.js` (separate Management and media scenarios; one intake in media setup and no Staff Manager traffic).

### Account-link credentials in request diagnostics

- **Rule**: Invitation and password-recovery credentials embedded in URLs must not appear in Platform request logs or exported spans. Retain method, route and status without the credential.
- **Sources**: Constitution II, FR-037, plan: Secrets, research R9, T033
- **Tasks**: T382
- **Occurrences**: Browser opens of `/invitations/{token}` and `/recovery/{token}` in Management UI `src/routes.tsx`; browser submissions to `/api/management/v1/auth/invitations/{token}/activate` and `/api/management/v1/auth/recovery/{token}` in API `Management/AuthEndpoints.cs`. Diagnostic sinks are API `Configuration/{LogRedaction,TelemetryRedaction}.cs` and the ASP.NET Core tracing registration in `Herberger.Platform.ServiceDefaults/Extensions.cs`.

### Management UI reflow at narrow widths

- **Rule**: At 320 CSS pixels, Management UI content and controls must remain available without horizontal scrolling outside genuine data tables (WCAG 2.2 SC 1.4.10).
- **Sources**: Constitution VIII; FR-015; US2/AC6; SC-007; T059.
- **Tasks**: T387
- **Occurrences**: `AppShell.tsx` and `pages/Settings.tsx` render unbroken account names; `pages/AnalysisDetails.tsx` renders unbroken filenames and match/team names; media deletion in `pages/Media.tsx` and job history in `pages/StaffManagers.tsx` can exceed the viewport through shared dialog sizing in `styles.css`.

### Visible captions in Management UI accessible names

- **Rule**: A button's accessible name includes its visible caption in each state, including when a pending caption replaces the idle one (WCAG 2.2 SC 2.5.3). A live progress announcement does not repair the button name.
- **Sources**: Constitution VIII; FR-015; US2/AC6; SC-007; T068.
- **Tasks**: T388
- **Occurrences**: Management UI `src/components/PendingButton.tsx` (changes the visible caption without changing the supplied `aria-label`), `src/pages/Members.tsx` (administrator access, reinvitation and member check), `src/pages/StaffManagers.tsx` (registration check), and `src/pages/EmailDeliveries.tsx` (retry).

### Management UI pointer target size

- **Rule**: The shared UX conventions require Management UI pointer targets of at least 24 by 24 CSS pixels. Check the activatable area, not just a visible glyph or the presence of an associated label.
- **Sources**: Constitution VIII; FR-015; US2/AC6; SC-007; T007; T068; `docs/ux-conventions.md`: Accessibility.
- **Tasks**: T389
- **Occurrences**: Management UI `src/styles.css` (`.checkbox input`) and `src/pages/{Members,Settings,Teams}.tsx` (invitation access, notification preference and coach selection). Standalone recovery and return links are in the target-size sweep.

### Actionable background tracking storage errors

- **Rule**: If browser storage cannot save or restore background-operation tracking, announce the failure and give the administrator a safe status-checking next step without implying that the operation failed or should be repeated.
- **Sources**: Constitution VIII; FR-015/016/017; US2/AC5-6; T007; T068.
- **Tasks**: T390
- **Occurrences**: Management UI `src/components/BackgroundOperations.tsx` (read and validation of saved entries, writes and the shared warning), used by `src/pages/{Media,Analyses,EmailDeliveries}.tsx`.

### Management UI field validation feedback

- **Rule**: Tie validation errors to the invalid control or group and make the specific correction discoverable when the result arrives. A generic summary alone does not identify the correction.
- **Sources**: Constitution VIII; FR-015/017; US2/AC6; SC-007; T007; `docs/ux-conventions.md`: Accessibility and Feedback.
- **Tasks**: T391, T408, T410, T411
- **Occurrences**: Management UI `src/components/TextField.tsx` and `src/pages/{SignIn,Members,StaffManagers,Teams,PasswordForm}.tsx`: sign-in email and password, member invitation, Staff Manager registration, team creation and rename, coach group selection, invitation activation and password reset.
- **Additional task and occurrence (T408)**: The reset-link request form in `src/pages/Recovery.tsx` disables native validation and submits blank or malformed email addresses. `Herberger.Platform.Api/Management/AuthEndpoints.cs` deliberately returns account-neutral `202` even when no request is queued; the UI needs to identify and announce input corrections without basing its response on account existence.
- **Additional occurrences (T410)**: The shared `src/pages/PasswordForm.tsx` retains its local mismatch state and notice until another submit. In both invitation activation (`src/pages/ActivateInvitation.tsx`) and password reset (`src/pages/Recovery.tsx`), matching values must not still be described or marked invalid after the mismatch is corrected.
- **Additional occurrences (T411)**: Server field errors in `src/components/useAction.ts` (also used by `useCreation.ts`) are held until another action runs. The consumers in `src/pages/{SignIn,Members,StaffManagers,Teams,PasswordForm}.tsx` pass those errors to `TextField` or the coach-selection fieldset after the submitted value changes. Sign-in, invitation, team creation and the shared password form also allow edits while the response is pending. The affected field and its announced correction must refer to the rejected value or selection, not the new draft.

### Assertive Management UI failure announcements

- **Rule**: Announce new failures assertively; keep routine progress and success polite, and do not re-announce an unchanged polling failure.
- **Sources**: Constitution VIII; FR-015/016; US2/AC5-6; SC-007; T007; `docs/ux-conventions.md`: Feedback.
- **Tasks**: T392, T409
- **Occurrences**: Management UI `src/pages/StaffManagers.tsx` (`SecretDialog` rejected and unconfirmed copy; `AttemptSettlement` retrying, timeout and unavailable states) and `src/components/DataTable.tsx` (`RefreshError` on Processing and Staff Manager job history).
- **Additional occurrences (T409)**: `src/pages/PasswordForm.tsx` shows a local mismatch description and focuses the confirmation field without publishing an assertive update. A repeated rejected submission from that field changes neither focus nor text. Both invitation activation (`src/pages/ActivateInvitation.tsx`) and password reset (`src/pages/Recovery.tsx`) use this form.

### Confirmation before revoking administrator access

- **Rule**: Revoking a member's administrator access requires the same named, consequence-specific confirmation as other revocations, with Cancel initially focused. Granting administrator access is not a revocation.
- **Sources**: Constitution VIII; FR-008/012/015; T007/T068; `docs/ux-conventions.md`: Destructive actions.
- **Tasks**: T393
- **Occurrences**: Management UI `src/pages/Members.tsx` (Remove administrator access on a member row calls the administrator-access PATCH directly; Revoke access on the same row already confirms). `src/pages/__tests__/Members.test.tsx` and `e2e/performance.spec.ts` currently exercise direct removal.

### Progress and results during modal dialogs

- **Rule**: Progress and final feedback for ongoing actions must remain visible and announced while a native modal makes the page behind it inert. Deliver each update once without moving keyboard focus.
- **Sources**: Constitution VIII; FR-015/016; US2/AC5-6; SC-007; T007/T068; `docs/ux-conventions.md`: Feedback.
- **Tasks**: T394, T397
- **Occurrences**: Management UI `src/components/Dialog.tsx` calls `showModal()`; `src/components/Notices.tsx` and `src/components/BackgroundOperations.tsx` announce outside the modal for video deletion, artifact deletion and email retry. The Staff Manager attempt settlement updates in `src/pages/StaffManagers.tsx` are also outside dialogs.
- **Additional occurrences (T397)**: `src/components/PageContinuation.tsx` renders pagination progress and success only in the page; `src/components/DataTable.tsx` mirrors errors but not those polite statuses. The page lists in `src/pages/{Members,Teams,Media,Analyses,StaffManagers}.tsx` stay mounted when their row dialogs open.
- **Additional occurrences (T399)**: `src/components/PageContinuation.tsx` and `src/components/DataTable.tsx` mirror retained list results, `src/components/BackgroundOperations.tsx` mirrors finished deletion and email-retry operations, and `src/pages/StaffManagers.tsx` mirrors already completed attempt settlements. Keep previously presented results on their original surface; opening or reopening an unrelated dialog is not a new result. Ongoing progress and results that arrive while the modal is open still need feedback.
- **Additional task and occurrences (T406)**: `src/components/AccessDeniedNotice.tsx` mirrors a retained denial as a new alert when an unrelated dialog opens, and mirrors fresh 401 guidance as text without the sign-in link that is now behind the modal. It is shared by background-operation status, creation and list controls, and the Analysis details, Members, Settings, Staff Managers and Teams pages; the Staff Manager attempt-settlement and background-operation polls can finish while an unrelated dialog is open.
- **Additional task and occurrences (T416)**: Retained live-list refresh errors in `src/components/DataTable.tsx` (Processing and Staff Manager job history), settlement retry and status-check errors in `src/pages/StaffManagers.tsx`, and storage warnings and ongoing receipt-check, cleanup and email-retry errors in `src/components/BackgroundOperations.tsx` enter the modal's assertive region as children rather than filtered results. They are inserted on each modal opening even when unchanged; fresh failures still need an assertive update.

### Guidance in empty administrative lists

- **Rule**: An empty list identifies what is missing and, where applicable, explains how the entries can be found or generated. An empty failure or audit list need not invite a user to create failures.
- **Sources**: Constitution VIII; FR-013/015; T007/T068; `docs/ux-conventions.md`: Lists.
- **Tasks**: T395
- **Occurrences**: Management UI `src/pages/Analyses.tsx` (stage filter), `src/pages/EmailDeliveries.tsx` (queued, sent and all filters), and `src/pages/StaffManagers.tsx` (job history).

### First keyboard stop on direct Management entry

- **Rule**: Skip to main content is the first keyboard stop on direct document entry; programmatic heading focus after in-app navigation is a separate behavior.
- **Sources**: Constitution VIII; FR-015; US2/AC6; SC-007; T068; `docs/ux-conventions.md`: Accessibility.
- **Tasks**: T396
- **Occurrences**: Management UI `src/AppShell.tsx` focuses the heading on mount when it already exists, including the direct invitation, recovery request, password reset and fallback routes in `src/routes.tsx`.
- **Additional occurrences (T398)**: `src/AppShell.tsx` treats the initial redirects in `src/routes.tsx` (`/` and signed-out protected routes) and `src/pages/SignIn.tsx` (existing member session) as in-app navigation. In Chromium, direct signed-out entry to `/`, `/teams` and an analysis link, and signed-in entry to `/sign-in`, focused the destination heading before the first Tab.

### Available recovery guidance on unknown Management routes

- **Rule**: An error's next step must be usable in the visitor's current session state. Do not point to administration navigation when it is not rendered.
- **Sources**: Constitution VIII; FR-015/017; T007/T068; `docs/ux-conventions.md`: Error messages.
- **Tasks**: T400
- **Occurrences**: Management UI `src/routes.tsx` (`NotFound` directs everyone to the menu), while `src/AppShell.tsx` renders the menu only for signed-in administrators. The signed-out page in Chromium offered no recovery link.

### Automated accessibility scans for every Management page

- **Rule**: Exercise each Management page with the automated axe gate after its actionable content has rendered; checking a heading alone does not scan the page.
- **Sources**: Constitution VII/VIII; FR-015; US2/AC6; SC-007; T059; `contracts/management-api.md`: Accessibility.
- **Tasks**: T402
- **Occurrences**: Management UI `e2e/administration.spec.ts` checks the unknown-address heading but never calls `expectAccessible` on that route. The distinct sign-in, menu, contact and retry states are in `src/routes.tsx` (`NotFound`).
- **Additional occurrences (T403)**: The signed-in route loop in `e2e/administration.spec.ts` waits for headings and titles, which are rendered before the first list response on Members, Teams, Media, Processing, Staff Managers, Email deliveries and Access denials.

### Named contact on Management permission denials

- **Rule**: A known member denied access to a Management endpoint gets the same administrator-contact guidance for equivalent routes; non-Management denials do not gain contact data.
- **Sources**: FR-005/017/041; US2/AC4; T069; `contracts/management-api.md`.
- **Tasks**: T404
- **Occurrences**: `Herberger.Platform.Api/Authorization/DenialResultHandler.cs` uses a case-sensitive Management prefix in `ForbiddenAsync`, independently of ASP.NET Core route matching.

### Stored outcome replay for the mapped Staff operation

- **Rule**: A duplicate report routed to the Staff outcome operation returns the stored result unchanged. Ended credentials remain unusable on other operations.
- **Sources**: FR-029/031; US5/AC6; US6/AC4; T090/T097; `contracts/staff-api.md`.
- **Tasks**: T405, T471, T482
- **Occurrences**: `Herberger.Platform.Api/Authentication/StaffCredentialHandler.cs` uses a case-sensitive path check in `IsUsable` instead of the outcome POST mapped in `Staff/JobEndpoints.cs`.
- **Additional occurrence (T471)**: `research.md` R3 describes unconditional invalidation after success or failure, omitting the outcome-only replay exception in `contracts/staff-api.md` and `JobOutcomeContractTests.cs`.
- **Additional occurrences (T482)**: `data-model.md` Job Attempt says the credential is invalid once `ended_at` is set and then gives an imprecise replay exception. Its Authorization Rules table lists only an open attempt. Document the mapped outcome-only exception for already stored outcomes without resolving OD14.

### Supported API version in fallback routes

- **Rule**: The fallback must recognize supported major versions using the same matching semantics as mapped API routes. An unknown endpoint within a supported version receives 404, not `unsupported-version`.
- **Sources**: FR-007/017/041; T030/T038; `contracts/http-conventions.md`: Versioning.
- **Tasks**: T407
- **Occurrences**: `Herberger.Platform.Api/Routing/ApiRoutes.cs` (`MapApiFallbacks` and `Unmatched` for Management, Client and Staff). Literal route segments match `V1`, but the shared fallback tests the version against `v1` using an ordinal case-sensitive comparison.

### Final feedback for a rejected earlier draft

- **Rule**: A confirmed rejection still needs a visible, actionable final result after the draft changes. If none of the field corrections still applies, announce that the earlier submission was rejected without describing the current draft as invalid.
- **Sources**: Constitution VIII; FR-015/016/017; US2/AC5–6; SC-006; T007/T068; `contracts/management-api.md`: Responsiveness.
- **Tasks**: T412
- **Occurrences**: Management UI `src/components/useAction.ts` suppresses request-level feedback for a field rejection even when the set of applicable corrections is empty. Editable submissions are sign-in (`src/pages/SignIn.tsx`), member invitation (`src/pages/Members.tsx`), team creation (`src/pages/Teams.tsx`), and invitation activation and password reset (shared `src/pages/PasswordForm.tsx`). `src/components/useCreation.ts` also checks or retries earlier invitation and team submissions against the current draft.

### Terminal results in Management team editors

- **Rule**: Once a team is confirmed archived or missing, whether after a save rejection or an exact team read, the editor must give the administrator an actionable way back to the updated list, not invite another edit or retry of the same check. Transient read failures stay retryable.
- **Sources**: Constitution VIII; FR-008/009/015/017; US2/AC5–6; `contracts/management-api.md`: Administration; `docs/ux-conventions.md`: Error messages.
- **Tasks**: T417, T418, T419
- **Occurrences**: Management UI `src/pages/Teams.tsx` (`CoachesDialog` offers Retry assignments and keeps a stale row after an archived or missing result; `useTeamEdit` and `TeamSaveFeedback` leave Check current team and earlier review guidance visible after a terminal result while checking or reconciling a rename or coach-assignment save).
- **Additional occurrences**: In `src/pages/Teams.tsx`, `ArchiveDialog.check` treats an exact not-found result as an unconfirmed mutation and invites another check. `ArchiveDialog.submit` and the shared rename/coach-assignment `useTeamEdit.save` leave mutation controls and a stale list row after the team endpoint definitively reports that the team is missing.
- **Additional occurrences (T419)**: `Herberger.Platform.Api/Management/TeamsEndpoints.cs` (`ChangeAsync`) returns a conflict specifically for an archived team before comparing the submitted version. The Management UI `src/pages/Teams.tsx` (`useTeamEdit.save`) treats it like an ordinary conflict for both rename and coach assignments, leaving the stale active row until a manual check and leaving rename submission available. `ArchiveDialog.submit` already checks the exact record on conflict and succeeds when it confirms the archive.

### Keyboard focus after a Management status check replaces its control

- **Rule**: If a status check removes its focused trigger, restore focus to a logical surviving control or landmark after the update. Leave focus alone if the control survives or the user moved elsewhere.
- **Sources**: Constitution VIII; FR-010/015/017; US2/AC6; SC-007; T007/T068; `docs/ux-conventions.md`: Accessibility.
- **Tasks**: T420
- **Occurrences**: Management UI `src/pages/StaffManagers.tsx` (`checkRevocation` and the list-row Check registration handler). If the exact read confirms an active registration, the row replaces Check registration with Revoke. The promise continuation can run before React removes the check button; a keyboard activation in Chromium left focus on the document body.

### Staff Manager role and discovery terminology

- **Rule**: Describe a Staff Manager as the contributor's program that discovers and claims jobs and supervises processing containers. Distinguish limited discovery metadata from access to a claimed job's inputs.
- **Sources**: Constitution I/VIII; FR-015/028; US5/AC1; T007; `docs/ux-conventions.md`: Domain terms; `contracts/staff-api.md`: Manager endpoints.
- **Tasks**: T421
- **Occurrences**: Management UI `src/pages/StaffManagers.tsx` (page introduction calls Staff Managers computers and says they see only jobs they have claimed, despite the available-jobs discovery contract).
- **Additional task and occurrence (T473)**: The public summary in `Herberger.Platform.Processing/Workflows/AnalysisWorkflow.cs` says Staff Managers do the processing. Staff Managers discover and claim work and supervise the Staff Containers that run detection or rendering. The summary also cites FR-034 (one stamp per club) for restart persistence instead of FR-027.
- **Additional task and occurrences (T487)**: `data-model.md` Authorization Rules describes Manager discovery as kind and resource needs only and omits the self-registration read. `ManagerEndpoints.cs` also omits the job ID in its discovery summary. `contracts/staff-api.md` and the live contract tests describe the additional claim metadata and the Manager's own registration, without granting access to job inputs.

### Team archive reconciliation timing

- **Rule**: The Management timing gate must measure the actual final result of archive reconciliation. A definitive 404 ends the action with Close-only guidance; a transient read failure is a separate retryable outcome.
- **Sources**: Constitution VII/IX; FR-016; US2/AC5; SC-006; T060; `contracts/management-api.md`: Responsiveness.
- **Tasks**: T422
- **Occurrences**: Management UI `e2e/performance.spec.ts` (reconciliation checks and retries, stale-version archive scenario) expects retry guidance after a 404 and then attempts another check in the same dialog. Chromium reported no matching final result and showed the Close-only missing-team guidance from `src/pages/Teams.tsx` (`ArchiveDialog`).

### Final feedback for Management list filters

- **Rule**: An explicit filter change must display its successful completion and announce the result once while focus stays on the filter, including a successful empty result. Silent polling and obsolete responses must not replay the announcement.
- **Sources**: Constitution VIII; FR-015/016; US2/AC5–6; SC-007; T007/T068; `docs/ux-conventions.md`: Feedback and Accessibility.
- **Tasks**: T423, T425
- **Occurrences**: Management UI `src/pages/Analyses.tsx` (stage) and `src/pages/EmailDeliveries.tsx` (delivery status) keep focus on the filter. `src/components/usePagedList.ts` resets first-page state on a path change, and `src/components/{DataTable,PageContinuation}.tsx` renders fresh rows or empty guidance but clears the live message on success unless this was a first-page retry or continuation. Filter cases in `e2e/performance.spec.ts` check rows and empty text for visibility, not announcement.
- **Additional occurrences (T425)**: Both filters now announce matching and empty results, but `src/components/PageContinuation.tsx` renders that success notice in a clipped `.visually-hidden` span. Chromium showed the matching notice measured 1 by 1 CSS pixels on each list. `e2e/administration.spec.ts` asserts its text regardless of clipping, and `e2e/performance.spec.ts` measures rows or empty guidance rather than a visible completion notice.

### First-page retry feedback during live polling

- **Rule**: Announce the outcome of the explicit first-page retry once and label it as that read's result, not the current contents. A successful background poll can update rows and focus targets, but it must not rewrite or replay the earlier retry result.
- **Sources**: Constitution VIII; FR-015/016; US2/AC5–6; SC-007; T007/T068; `docs/ux-conventions.md`: Feedback and Accessibility.
- **Tasks**: T424, T429
- **Occurrences**: Management UI `src/components/usePagedList.ts` retains `firstPageRetry` during automatic refreshes; `src/components/PageContinuation.tsx` infers the retry result from the current rows. Chromium reproduced the live-region change from `No items found.` to `List loaded.` with no new action on Processing (`src/pages/Analyses.tsx`) and Staff Manager job history (`src/pages/StaffManagers.tsx`).
- **Additional occurrences (T429)**: The snapshot now stays stable, but the default empty notice in `src/components/PageContinuation.tsx` does not identify it as the retry result. The controlled-clock cases in `e2e/administration.spec.ts` confirm that both live lists still display `No items found.` alongside the first row added by polling. The separate coach picker uses a custom label and does not poll.

### Explicit Management list reads during operation reloads

- **Rule**: An operation-triggered list reload must not silently cancel an explicit paged read. Keep visible pending feedback until there is a visible and announced success or actionable failure, without losing keyboard focus or applying stale list data.
- **Sources**: Constitution VIII; FR-015/016; US2/AC5–6; SC-006/007; T007/T068; `contracts/management-api.md`: Responsiveness; `docs/ux-conventions.md`: Feedback.
- **Tasks**: T426
- **Occurrences**: Management UI `src/components/usePagedList.ts` (`reload` invalidates the active request and resets its explicit paging and retry state) and `src/components/PageContinuation.tsx` (an ordinary first-page reload has no success notice). In Chromium, releasing a deletion receipt in `src/pages/{Media,Analyses}.tsx` via `src/components/BackgroundOperations.tsx` or a delivery retry status update in `src/pages/EmailDeliveries.tsx` cleared `Loading…` without a result for both **Load more** and first-page **Try again** on each list.

### Live list recovery after an interrupted page load

- **Rule**: A transient error reading pages after an operation reload must not stop a live list from updating. Resume bounded reads from fresh cursors without turning a background refresh into a successful explicit paging action.
- **Sources**: Constitution VIII; FR-011/015/016/033; US2/AC5–6; T068/T115; `docs/ux-conventions.md`: Feedback and Accessibility.
- **Tasks**: T427, T428, T430
- **Occurrences**: Management UI `src/components/usePagedList.ts` sets `needsRebase` on failure and skips every subsequent poll while that flag is set. In `src/pages/Analyses.tsx`, both `useMediaDeletions(list.reload)` (tracked artifact deletion receipt) and `confirmDelete`'s unsuccessful-submission reconciliation can trigger that rebuild while **Load more** is pending. A controlled Chromium receipt scenario returned one 503 during the rebuild; no list read followed in six poll intervals, so stale rows remained despite the server being ready to answer.
- **Additional occurrences (T428)**: With no explicit paged read in progress, the same two Processing reload triggers select the ordinary first-page path. `src/components/usePagedList.ts` clears `depth` and `cursor` before fetching, and a transient failure leaves `depth` at zero while the polling loop requires positive depth to issue a read. This is separate from the recovered paged-rebuild path. Staff Manager job history also polls but does not subscribe to operation reloads.
- **Additional occurrences (T430)**: The same polling gate in `src/components/usePagedList.ts` skips a transient initial or explicit first-page retry error because neither read sets `reloadFailed`. Chromium observed no new read across two poll intervals after the endpoint recovered, both after the first error and after a failed keyboard retry, on Processing entry, after a Processing stage change (`src/pages/Analyses.tsx`), and on opening Staff Manager job history (`src/pages/StaffManagers.tsx`).

### Deterministic Management keyboard regression setup

- **Rule**: Keyboard regression scenarios must establish their intended session and complete draft values before exercising the behavior under test. Incidental authentication or keyboard-entry races must not make the full automated suite flaky; retain separate real authentication and keyboard-only coverage.
- **Sources**: Constitution VII; plan: testing and quality tooling (research R15); T059/T127.
- **Tasks**: T431, T433, T449, T469, T480
- **Occurrences**: Management UI `e2e/administration.spec.ts` shared `signIn`, `keyboardFill`, `keyboardPress` and `tabTo` setup. The background-result dismissal regression timed out during sign-in with no signed-in session; the Staff Manager dialog-return regression submitted only `R` from its intended `Runner <UUID>` name and waited for the wrong secret dialog. Each passed in the other full run, and the six initial browser failures passed together in isolation. The serial full suite still failed on the Staff Manager case; the investigation must distinguish test setup from a demonstrated application focus/input race.
- **Additional occurrences (T433)**: In `e2e/administration.spec.ts`, the full suite timed out before the 320-CSS-pixel Media reflow test could reach the seeded video's Delete button via `keyboardPress`. Its stubbed session and video list are part of setup, not the behavior under test. Three isolated runs passed, so the failure does not yet identify an application reflow or focus defect.
- **Additional occurrences (T449)**: The shared frozen-clock receipt-focus fixture in `e2e/administration.spec.ts` advances exactly five seconds from visible acknowledgement rather than synchronizing with the receipt poll scheduled by `src/components/BackgroundOperations.tsx`. The email-delivery denial variant timed out with the receipt still pending, before moving focus to Retry. All video, artifact and email variants passed on focused rerun; this does not demonstrate a product focus failure.
- **Additional occurrence (T469)**: In `e2e/administration.spec.ts`, the direct-entry unknown-address case timed out waiting for the `Page not found` heading in the full run and one of three focused runs, before it checked keyboard behavior. `App.test.tsx` verifies the fallback heading in isolation. The browser failure does not yet distinguish test setup from the shipped route.
- **Additional occurrence (T480)**: In `e2e/administration.spec.ts`, the live keyboard-only sign-in and administration walkthrough did not reach Members in the full browser run. The failure snapshot showed the no-session message on the Sign in page. The focused rerun passed, so this locates an intermittent failure without establishing whether the fixture or application caused it.

### Access-denial auditing for rejected account links

- **Rule**: Rejected single-use invitation and password-reset link credentials must produce an administrator-visible denial audit without disclosing the credential, account or rejection reason, and without changing the account-neutral response.
- **Sources**: FR-005; T029; `contracts/http-conventions.md`: Errors; `research.md`: R13.
- **Tasks**: T434
- **Occurrences**: `Herberger.Platform.Api/Management/AuthEndpoints.cs` returns the standard 404 directly in `ActivateAsync` and `ResetPasswordAsync` after rejecting the link, bypassing the existing `AccessDenialRecorder` path.

### Deterministic Management session timing fixtures

- **Rule**: Each timed session action must establish its intended initial state before measuring that action. Isolated passes do not replace a passing full suite, and a setup failure is not evidence that the action missed its feedback budget.
- **Sources**: Constitution VII/IX; plan: testing; FR-016; US2/AC5; SC-006; T060/T127.
- **Tasks**: T435, T454, T479
- **Occurrences**: `Herberger.Platform.ManagementUi/e2e/performance.spec.ts`, unknown-address session retries on entry. The full suite timed out at the initial session-unavailable alert before measuring a retry (197 passed, 1 failed). The entry and unconfirmed-sign-out variants share the setup and both passed three isolated repetitions.
- **Additional occurrences (T454)**: `e2e/performance.spec.ts` full run passed 196 cases but the shared data table continuation timed out locating Load more on Teams, and the Media sign-in continuation did not reach the expected signed-out route. Both passed in isolation. The full run had competing Docker workloads; diagnose the setup before attributing either failure to the application.

- **Additional occurrences (T479)**: In `src/pages/__tests__/Teams.test.tsx`, the successful late-create variant timed out waiting for Load more in the normal and one-worker suites and in the isolated Teams matrix. In `src/pages/__tests__/Members.test.tsx`, the empty-list guidance and pending revocation-dialog denial cases timed out during initial load in the one-worker suite and both passed in isolation. All three still showed loading before the assertion under test; that does not establish a product denial or empty-state defect.

### Non-disclosing Management denial feedback

- **Rule**: A confirmed denial must not reuse a protected record label in the visible message, accessibility tree or modal announcement. Preserve actionable guidance and distinguish temporary failures from denials.
- **Sources**: Constitution VIII; FR-005/017; US2/AC4/6; `docs/ux-conventions.md`: Error messages.
- **Tasks**: T436
- **Occurrences**: `StaffManagers.tsx` job history and revocation-settlement check; `DataTable.tsx` caption and alert; `BackgroundOperations.tsx` video, artifact and email status or receipt failures; `AccessDeniedNotice.tsx` modal mirror.

### Canonical Management artifact and Staff Manager labels

- **Rule**: Name a stored result an artifact, its kind by its specific name, and the contributor program a Staff Manager. A single-artifact delete confirmation must not imply bulk deletion.
- **Sources**: Constitution VIII; FR-015; T007/T059; `docs/ux-conventions.md`: Domain terms and Destructive actions.
- **Tasks**: T437
- **Occurrences**: `Analyses.tsx` list column and delete confirmation, `AnalysisDetails.tsx` list and empty state, `Media.tsx` deletion scope, and `StaffManagers.tsx` one-time secret instructions.

### Named antiforgery header on protected Management mutations

- **Rule**: Protected Management mutations require the documented header; choosing a different token transport must not satisfy that contract. Public account flow policy is separate.
- **Sources**: `contracts/http-conventions.md`: Transport and authentication; FR-002/003; T026.
- **Tasks**: T438
- **Occurrences**: `ManagementCookieSetup.cs` shared filter and `Api/Program.cs` protected route group, including JSON and bodyless member, team, Staff Manager, email and media mutations.

### Safe cause of terminal analysis failure

- **Rule**: Preserve a known Platform-authored terminal job cause in the analysis failure alongside the stage and next action. Do not copy arbitrary Staff report text.
- **Sources**: FR-033; US4/AC4; FR-028a; T104/T111.
- **Tasks**: T439
- **Occurrences**: `JobCoordinator.cs` stores the cause, but `AnalysisWorkflow.cs` discards it at settlement. Client and Management analysis endpoints and both requester failure templates rely on the saved analysis reason.

### Initialization marker for an uncategorized process exit

- **Rule**: A supervisor-written failure state for the current attempt must be recognized as a failed bootstrap, distinct from a malformed marker or a stale result. It must not open readiness.
- **Sources**: US1/AC2; FR-035/039; `contracts/operations.md`: Readiness.
- **Tasks**: T440
- **Occurrences**: Workload `compose.yaml` writes the fallback `bootstrap` state after a nonzero exit; `InitializationStatusFile.cs` rejects it as an unrecognized state before checking the attempt.

### Initialization success after process exit

- **Rule**: A Compose attempt cannot open readiness until its one-shot initializer exits successfully. The supervisor's confirmed exit, not a child's pre-exit success marker, finalizes the attempt.
- **Sources**: Constitution III; FR-035; US1/AC1–2; SC-001; `contracts/operations.md`: `initialize` and Readiness.
- **Tasks**: T441, T452
- **Occurrences**: `InitializeCommand.RunAsync` publishes success inside asynchronous teardown; `InitializationStatusFile`/`ReadinessGate` accept it; the shared workload `compose.yaml` supervisor observes the actual exit later and its result is inherited by the HTTPS overrides and installer.
- **Further occurrence (T452)**: `research.md` R8 still attributes the gate to a Compose completion dependency even though the deployed coordinator now gates on the current supervisor-confirmed exit, as described in `contracts/operations.md`.

### Durable job checkpoint in Compose restart tests

- **Rule**: An automated restart test must establish the specific persisted job and checkpoint and verify its injected state change before judging workflow recovery.
- **Sources**: Constitution VII; US6/AC2; SC-004; T116/T127.
- **Tasks**: T443
- **Occurrences**: `ComposeStampSmokeTests.VerifyAutomaticRestartAsync` admits a default empty `JobId` and does not assert the outcome update touched a row. The image-backed authenticated SMTP variant regained readiness but never observed the analysis fail.

### Machine-readable Management antiforgery contract

- **Rule**: Each protected Management mutation must declare the enforced `X-XSRF-TOKEN` request header in OpenAPI and have drift coverage for that declaration. Public account operations keep their documented exceptions.
- **Sources**: FR-041; SC-009; research R4; `contracts/http-conventions.md`: Transport and authentication.
- **Tasks**: T444
- **Occurrences**: `management.v1.openapi.yaml` places the requirement only in cookie scheme prose for all protected writes; `OpenApiSetup.CheckParameters` checks only path/query bindings. `ManagementCookieSetup` already enforces the runtime header.

### Direct streaming of multipart request parts

- **Rule**: Stream each incoming part directly into its corresponding private S3 multipart part without staging it in full. Preserve resumability and exact-size enforcement.
- **Sources**: FR-019; original T081; research R5.
- **Tasks**: T445
- **Occurrences**: Client video and Staff artifact part requests both go through `UploadSessionService` to `ObjectStore.UploadPartAsync`, which spools non-seekable request bodies to a temporary file before starting the S3 request.

### Optional SMTP secret for unauthenticated relays

- **Rule**: A stamp configured for unauthenticated SMTP can omit the password file; authenticated relays still require a readable runtime key-per-file secret.
- **Sources**: `contracts/operations.md`: Secrets; original T054.
- **Tasks**: T446, T447
- **Occurrences**: Workload `compose.yaml`, `compose.caddy.yaml` and `compose.reverse-proxy.yaml` always mount `smtp_password`; `install.sh` always copies it; the runbook and `actions/test/performance.sh` use an empty placeholder. `Program.cs` already requires it conditionally.
- **Further occurrences**: `MailKitSmtpSender.cs` still treats whitespace-only usernames as authenticated, unlike the startup, installer and Bicep checks. The operations configuration table and quickstart §5 still describe the username or password as unconditionally required.

### Reproducible local validation sequence

- **Rule**: Local instructions for the automated Platform suites must put the same prerequisites in place as the prepare, build and test actions.
- **Sources**: plan: Testing; original T011 and T127.
- **Tasks**: T448
- **Occurrences**: `quickstart.md` §1–2 and `src/platform/actions/test/README.md` omit the prerequisite build sequence. Playwright global setup refuses to run before the UI build, image-backed Compose tests require `herberger-platform:ci`, and the Aspire test requires local HTTPS setup.

### Explicit persistence of sign-in lockout state

- **Rule**: Both member sign-in paths must honor the persisted Identity lockout state and explicitly handle a failed write when recording or resetting the failure count.
- **Sources**: Constitution VI; research R2; Client API contract, Session; original T024, T065 and T079.
- **Tasks**: T450
- **Occurrences**: Client and Management `AuthEndpoints.cs` both ignore `AccessFailedAsync` and `ResetAccessFailedCountAsync` results. `MemberUserStore.cs` returns a concurrency failure when the versioned `SaveMemberAuthCommand.sql` update does not apply.

### Access Denial retention across restarts

- **Rule**: Retain Access Denial entries for the stated 90-day window even when the stamp restarts more often than its scheduled purge; audit reads do not return expired entries while cleanup is pending.
- **Sources**: FR-005; research R13; `data-model.md`: Access Denial; T029/T039.
- **Tasks**: T451
- **Occurrences**: `AccessDenialPurgeService.cs` waits one day before its first purge; `ListAccessDenialsQuery.sql` and `AccessDenialsEndpoints.cs` page without an age cutoff; `AccessDenialRecordingTests.cs` directly runs the purge instead of exercising startup or an overdue read.

### Live policy has no unused shadow implementation

- **Rule**: Remove production policy helpers that have no live caller; verify eligibility at the actual database-backed boundary without weakening transactional enforcement.
- **Sources**: Constitution VI and VII; original T022/T027/T078/T095/T096/T108.
- **Tasks**: T453
- **Occurrences**: `AccessPolicy.cs` declares unused team-scope predicates alongside live SQL checks; `NotificationRules.JobFailedRecipients` is only called by `JobTests.cs`, while the live recipient snapshot uses `JobFailureNotifications.CaptureAsync.sql`. `Team.cs`, `Match.cs`, `Video.cs`, `Analysis.cs`, `Job.cs` and `ResourceNeeds.cs` also have unused or test-only transition/validation members listed in T453; `AnalysisRows.ToAnalysis` has no caller.

### Media read boundary documentation

- **Rule**: Describe caller-facing YARP reads separately from the .NET relay for inspection and preparation, including which layer sees the presigned destination and which response details the Platform changes.
- **Sources**: Plan media reads and inspection (research R6/R10); `contracts/http-conventions.md`, Media reads.
- **Tasks**: T455.
- **Occurrences**: `research.md` R6 describes the response as unchanged despite `MediaReadForwarder.cs` filtering headers and replacing selected error bodies; R10 describes ffprobe reading the presigned URL directly despite the production substitution in `FfmpegSupervisor.cs` and `MediaSourceRead.cs`, shared by `MediaInspector.cs` and `MediaPreparer.cs`.

### Conditional media contract verification

- **Rule**: Live contract tests verify the advertised range validators and date preconditions on each Client and Staff media read interface, preserving streamed GETs and bodyless HEADs.
- **Sources**: Constitution VII; FR-041; SC-009; `contracts/http-conventions.md`: Media reads; Client and Staff v1 OpenAPI.
- **Tasks**: T456
- **Occurrences**: `MediaReadTests.cs` exercises `If-Range` with strong ETags only on Client playback. Shared `MediaHeadContract.cs` tests basic range, ETag preconditions and unsatisfiable ranges, but not HTTP-date preconditions or `If-Range` on the callers in `ClientVideosContractTests.cs`, `ClientAnalysesContractTests.cs` and `JobCredentialIsolationTests.cs`. `OpenApiSetup.cs` does not independently check these handler-consumed headers.

### Performance gate documentation

- **Rule**: The performance design identifies the check that actually enforces each stated budget. Browser interaction timings, HTTP load, Compose resource measurement and restart recovery are distinct gates.
- **Sources**: plan: Performance Goals (research R16); SC-004/006; original T123.
- **Tasks**: T458
- **Occurrences**: `research.md` R16 attributes all targets to k6, but `e2e/performance.spec.ts` measures visible feedback, `src/platform/actions/test/performance.sh` runs k6 and checks cgroup memory and workload overlap, and `WorkflowRecoveryTests.cs` and `ComposeStampSmokeTests.cs` enforce recovery after readiness.

### Complete analysis media deletion verification

- **Rule**: The completed-analysis video deletion regression must verify removal from private storage and loss of coach access for every published artifact kind, not only the overlay copy.
- **Sources**: FR-026; original T107.
- **Tasks**: T459
- **Occurrences**: `MediaDeletionTests.cs` seeds an overlay-only completed analysis in its deletion case; `DeleteVideoArtifactsCommand.sql` targets both artifact kinds, but the case does not assert the detection result is removed from RustFS or stops streaming.

### Platform project inventory

- **Rule**: The plan's deliverable count distinguishes the .NET projects from the separate React/Vite project and the .NET test projects.
- **Sources**: `plan.md`: Technical Context and Project Structure; original T004/T006.
- **Tasks**: T460
- **Occurrences**: The Scale/Scope summary in `plan.md` calls all nine Platform areas .NET projects; the project tree, `src/platform/Herberger.Platform.slnx` and `src/platform/src/README.md` show eight .NET projects and one Management Web UI project.

### Runnable Compose deployment verification pointers

- **Rule**: The deployment verification docs point to the shipped workload and use the same Compose input files and project selection for status checks as for startup.
- **Sources**: `plan.md`: Project Structure and one-shot initialization; FR-035/039; `contracts/operations.md`: Services and Readiness; original T043/T051/T054.
- **Tasks**: T461
- **Occurrences**: `plan.md` puts `compose.yaml` directly under `deploy/` rather than `deploy/workload/`; `quickstart.md` §5 drops `--env-file` from the `ps` command. Bare `ps` failed required interpolation from the repository root; the same command with the documented example environment succeeded.

### Distinct startup failure verification

- **Rule**: The startup verification guide distinguishes a process that exits before listening from a running Platform that withholds readiness.
- **Sources**: US1/AC2–3/5; FR-043; SC-001; `contracts/operations.md`: Secrets and Readiness; original T042/T127.
- **Tasks**: T462.
- **Occurrences**: `quickstart.md` §2 expects an HTTP 503 for missing secrets together with migration failures and older schemas. `SecretsTests.cs` checks named process failure and no readiness; `ReadinessTests.cs` and `ComposeStampSmokeTests.cs` check the running-but-not-ready response. The operations contract and workload runbook already distinguish the two outcomes.

### Named action on destructive confirmation buttons

- **Rule**: The confirm button repeats the specific action named in the dialog; the dialog still names the item and consequence and initially focuses Cancel.
- **Sources**: FR-015; `docs/ux-conventions.md`: Destructive actions; original T007/T068.
- **Tasks**: T463.
- **Occurrences**: Management `src/pages/StaffManagers.tsx` titles the dialog "Revoke Staff Manager" but labels the final button "Revoke". The member, team, video and artifact confirmation buttons already repeat the named action.

### Management email retry receipt documentation

- **Rule**: The Management contract narrative describes how an administrator follows an individual email retry without confusing a later retry of the same delivery for the original operation.
- **Sources**: FR-041; SC-009; `contracts/management-api.md`: Email.
- **Tasks**: T464.
- **Occurrences**: The Email row in `contracts/management-api.md` describes only lookup by delivery ID. `EmailDeliveriesEndpoints.cs` returns a receipt `Location` for a supplied operation ID, and Management `src/components/BackgroundOperations.tsx` follows the distinct per-retry route. `management.v1.openapi.yaml` declares the ID and route but not the conditional 202 `Location`; `AdministrationContractTests.cs` constructs the expected path instead of asserting the response header.

### Durable final-job-failure notification documentation

- **Rule**: Describe final job failure as atomic capture of eligible recipients at failure time, then bounded, restart-safe outbox enqueueing. It is not one immediate email insert per recipient in the terminal write transaction.
- **Sources**: Plan: email outbox (research R11), FR-038a/038b, US4/AC7.
- **Tasks**: T465
- **Occurrences**: `research.md` R11, `data-model.md` Job and Email Delivery notes, `quickstart.md` §2 claim expiry row, and `JobCoordinator.cs` summary. The implemented path is `JobCoordinator.SettleAsync` → `JobFailureNotifications.CaptureAsync.sql` → `JobCoordinator.AnnounceJobFailuresAsync`, covered by `ClaimExpiryTests.cs`.

### Completed results survive restart

- **Rule**: Verify restart preserves both artifacts of an already completed analysis; checking only overlay status and media type does not establish that the saved results remain intact.
- **Sources**: SC-004, US6/AC1, original T116.
- **Tasks**: T466
- **Occurrences**: `WorkflowRecoveryTests.Analyses_keep_their_stage_and_results_and_continue_after_a_restart` checks overlay status and media type for the pre-existing analysis, but not its bytes or the existing detection result. A separate assertion checks overlay bytes only for the analysis that finishes after restart.

### Readiness status JSON is not a problem document

- **Rule**: Failed `GET /health/ready` probes return the documented status/check JSON. Ordinary requests rejected at the readiness gate use an RFC 9457 `not-ready` problem document and `Retry-After`, with a bodyless HEAD response.
- **Sources**: FR-035/039; `contracts/http-conventions.md`: Errors and Health; `contracts/operations.md`: Readiness; `research.md` R13.
- **Tasks**: T468, T475.
- **Occurrences**: The general Errors section of `contracts/http-conventions.md` and the error decision in `research.md` R13 omit the exception implemented by `ReadinessMiddleware.cs` and described by the Health section. `ReadinessTests.cs` distinguishes probe status from gated-request problems.
- **Additional occurrences**: All three v1 OpenAPI documents have an unreferenced `NotReady` component; existing operation-level dependency `503` entries do not describe the readiness gate. `contracts/operations.md` omits `dependency-unavailable` with check `bootstrap`; `ReadinessTests.cs` verifies this probe status and the separate `not-ready` response on ordinary requests.
- **Additional task and occurrence (T488)**: `research.md` R8 lists only `initializing` and `initialization-failed` before readiness. The Operations and HTTP contracts and `ReadinessTests.cs` already also distinguish `dependency-unavailable` for bootstrap-status reads, PostgreSQL and object-store failures.

### HEAD in consumer media endpoint tables

- **Rule**: List the bodyless `HEAD` counterpart beside each published Client and Staff media `GET` and point to the common conditional and range semantics.
- **Sources**: FR-006/023; `contracts/http-conventions.md`: Media reads; Client and Staff v1 OpenAPI.
- **Tasks**: T470
- **Occurrences**: The video-playback and artifact rows in `contracts/client-api.md` and the job-input row in `contracts/staff-api.md` list only `GET`. The shared OpenAPI and `MediaHeadContract.cs` callers already cover all three `HEAD` operations.

### Workflow Core attempt-end event documentation

- **Rule**: Document `job-attempt-ended` as the job-keyed wake-up event for persisted attempt settlement, including expiry; distinguish recovery publishing from client outcome replay and point compatibility evidence at the restart test.
- **Sources**: Plan: embedded Workflow Core and restart recovery (R7); FR-027/030/031; original T013/T099/T111/T117.
- **Tasks**: T472
- **Occurrences**: `research.md` R7 calls the event `job-attempt-failed` and credits the build task T010 rather than compatibility test task T013. `JobCoordinator.cs`, `AnalysisWorkflow.cs`, `StartupReconciler.cs` and `WithdrawalWakeupService.cs` agree on `job-attempt-ended`.

### Immutable test service images

- **Rule**: Automated Platform checks use immutable references for the third-party service images they launch, so the same source revision is tested against the same dependency builds. Operator image overrides remain available.
- **Sources**: Constitution VII; plan: Testing (R15).
- **Tasks**: T474
- **Occurrences**: PostgreSQL and RustFS in the .NET `PostgresFixture.cs` and `RustFsFixture.cs`, Playwright `e2e/global-setup.ts`, `AppHostSmokeTests.cs` via AppHost `Program.cs`, and workload `compose.yaml` used by `ComposeStampSmokeTests.cs` and `src/platform/actions/test/performance.sh`; Mailpit in the performance script's override.

### Upload completion is not publication

- **Rule**: Document Client completion as pending video inspection and Staff completion as a receipt for the subsequent outcome report. Include Staff-specific upload fields and the entire session lifecycle.
- **Sources**: FR-006/019/024/029/031; `contracts/http-conventions.md`: Upload sessions; plan R5.
- **Tasks**: T476.
- **Occurrences**: The common walkthrough and `research.md` R5 conflate completing an upload with publication; `contracts/staff-api.md` omits cancellation in its endpoint table, and the common create example omits the required Staff `kind`. The Client and Staff v1 OpenAPI files and `VideosEndpoints.cs` and `JobEndpoints.cs` distinguish the two responses.

### Caller-facing HTTPS and internal proxy transport

- **Rule**: Require caller-facing HTTPS without treating the deployment's trusted proxy hop or health probes as caller-facing HTTP interfaces.
- **Sources**: FR-002/006; `contracts/http-conventions.md`: Transport and authentication; `contracts/operations.md`: Services; plan R9.
- **Tasks**: T477.
- **Occurrences**: `contracts/http-conventions.md` names local development as the only cleartext exception, whereas AppHost uses HTTPS for callers and `TlsAndForwardedHeaders.cs`, `compose.caddy.yaml` and `compose.reverse-proxy.yaml` support an HTTP hop behind a trusted production proxy and cleartext health checks.

### Analysis completion notification eligibility

- **Rule**: Verify the requester eligibility rule on successful completion as well as terminal failure: opt-out, revoked membership and loss of team assignment each suppress delivery, and no other team coach takes the requester's place.
- **Sources**: Constitution VII; FR-038a/038b; US4/AC6; original T105.
- **Tasks**: T478
- **Occurrences**: `AnalysisWorkflow.cs` uses `NotificationRules.AnalysisOutcomeRecipient` for both outcomes. `AnalysisNotificationTests.cs` exercises all three ineligibility cases only for final failure; the successful render case verifies the eligible requester only.

### Live authorization ownership documentation

- **Rule**: The data model identifies the live enforcement layers: API policies and credential handlers, scoped reads, and transactional guards for protected writes. It does not imply a separate all-purpose Domain policy.
- **Sources**: Plan data model; FR-003 and FR-004; Constitution II and V.
- **Tasks**: T481.
- **Occurrences**: `data-model.md` Authorization Rules attributes all checks to Domain; the live map spans `Policies.cs`, `MemberValidationHandler.cs`, `StaffCredentialHandler.cs`, `CanCoachTeamQuery.sql`, `CoachWriteAccess.cs` and `AdministratorWrite.cs`.

### Access Denial recording after a transient write failure

- **Rule**: An authorization denial must retain an administrator-reviewable audit entry even when its first write fails transiently, without changing the standard public denial or exposing route values.
- **Sources**: FR-005; research R13; original T029.
- **Tasks**: T483
- **Occurrences**: `AccessDenialRecorder.cs` catches a PostgreSQL failure or timeout and logs it without preserving the entry for retry. Policy failures and explicit denials in `DenialResultHandler.cs`, protected-write authorization checks and the Staff outcome denial in `JobEndpoints.cs` use the same recorder.

### Accurate accessibility verification scope

- **Rule**: Describe what the default browser checks verify, what is quarantined, and what requires manual review without claiming full WCAG or all-task keyboard acceptance from automated checks alone.
- **Sources**: SC-007; plan: Testing; `quickstart.md` §2 and §7.2; `contracts/management-api.md` UI behavior; original T059/T127.
- **Tasks**: T484
- **Occurrences**: `quickstart.md` §2 lists keyboard completion of administrative tasks as default e2e evidence, and `contracts/management-api.md` attributes the full accessibility requirement to e2e. The plan's Constitution Check VIII and research R15 name axe without clearly delimiting manual evidence. `plan.md` Complexity Tracking records the #9 exception for one live walkthrough and `e2e/administration.spec.ts` retains separate real sign-in, focus and axe checks.

### Shipped identifier conventions

- **Rule**: The data model distinguishes Platform-generated UUIDv7 IDs, unchanged caller-selected creation UUIDs and storage keys that are not single UUIDs.
- **Sources**: Plan data model; `contracts/management-api.md` Administration; original T015.
- **Tasks**: T485
- **Occurrences**: `data-model.md` Conventions presents UUIDv7 `id` primary keys as universal. Members, teams and Staff Managers preserve Management UI creation UUIDs; the migrations also use composite and non-UUID keys.

### Bootstrap versus last-active-administrator protection

- **Rule**: Document the invited first administrator at bootstrap separately from the transactional protection against removing the last active administrator.
- **Sources**: FR-012; plan data model; `contracts/operations.md` `initialize`; research R12.
- **Tasks**: T486
- **Occurrences**: `data-model.md` Member says an active administrator always exists, although `InitializeCommand.cs` queues the first invitation before account activation. `research.md` R12 attributes the last-administrator rule to guarded updates; `AdministratorWrite.cs` and `MembersEndpoints.cs` serialize administrator changes and count active administrators before the versioned update.

### Authorization denial status documentation

- **Rule**: The error design distinguishes authentication challenges, forbidden requests and concealed resources, and does not infer the audit rule solely from the HTTP status.
- **Sources**: FR-005; plan Constitution Check VI and research R13; `contracts/http-conventions.md` Errors; `contracts/staff-api.md` Job endpoints.
- **Tasks**: T489
- **Occurrences**: `research.md` R13 says a denied request is `404` or `403`. `DenialResultHandler.cs` also returns and audits `401` on a failed credential check, and `JobEndpoints.cs` audits the non-disclosing `409` for an out-of-scope artifact reference in an outcome. `AccessDenialRecordingTests.cs` verifies all four responses and audit records. The shared HTTP and Staff contracts already document the respective public statuses.

## Open spec decisions

### OD1: Notification delivery after uncertain SMTP acceptance

- **Quality word**: one email.
- **Requirement**: FR-038a, US4/AC6–7, US5/AC2.
- **Open question**: If relay acceptance cannot be confirmed or durably recorded, should the Platform retry with a risk of duplicate delivery, or withhold an automatic retry with a risk of missed delivery?
- **Evidence**: `Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` sends before committing the delivery status in PostgreSQL. `ClaimDueEmailsQuery.sql` makes an expired queued lease eligible again. Clean acceptance followed by a failed SMTP teardown is already handled; losing the acceptance response or the durable status update is a separate case.

### OD2: Automatic email delivery attempt limit

- **Quality word**: up to three attempts.
- **Requirement**: FR-038, FR-038a (failed delivery); `data-model.md`: Email Delivery; `research.md`: R11; T032 and T039.
- **Open question**: Should an email be marked failed after three total automatic attempts, or after the initial send and three retries at 1, 5 and 15 minutes?
- **Evidence**: The data model caps `attempt_count` at three automatic attempts, and T039 expects terminal failure after three attempts. R11 and T032 specify all three delays. `Herberger.Platform.Email/Dispatch/EmailDispatcher.cs` implements those delays, and `EmailOutboxTests.cs` asserts four attempts including the initial send. This is separate from OD1: it applies even when each relay failure is confirmed.

### OD3: Management sign-out session and antiforgery policy

- **Quality word**: authenticated; unsafe methods.
- **Requirement**: FR-002/003, US2/AC4, `contracts/management-api.md`: Account flows; `contracts/http-conventions.md`: Authentication.
- **Open question**: Should sign-out remain a session-independent cookie-clearing operation, or should it require a member session and antiforgery validation? If a session is required, clarify how members without administrator access and stale sessions should sign out.
- **Evidence**: The Management contract prose omits sign-out from the session exceptions and the shared HTTP conventions require an antiforgery header on unsafe Management methods. The Management account-flow table and committed OpenAPI list sign-out as requiring no session, `Management/AuthEndpoints.cs` implements it that way, and `NoPermission.tsx` offers sign-out to a signed-in non-administrator.

### OD4: Notification preference update concurrency

- **Quality word**: versioned updates.
- **Requirement**: FR-038b, FR-007, `contracts/http-conventions.md`: Concurrency, `contracts/client-api.md`: Session, `contracts/management-api.md`: Settings.
- **Open question**: Should notification preferences be an explicit last-write-wins exception to the shared concurrency rule, or should both APIs require a matching version in a compatible contract revision? Requiring `If-Match` in v1 would reject requests that the published v1 operations currently accept.
- **Evidence**: The shared HTTP conventions require `ETag` on editable records and `If-Match` on updates. Neither `client.v1.openapi.yaml` nor `management.v1.openapi.yaml` advertises an `ETag` for `GET /me` or an `If-Match` parameter or `428` response for `PATCH /me/notification-settings`. Both `MeEndpoints.cs` implementations call `SetNotificationSettingCommand.sql`, which rechecks access and increments the member's version without checking the version the caller read.

### OD5: Human verification evidence for Platform acceptance

- **Quality word**: clean-machine, accessible, unassisted and independently reviewed.
- **Requirement**: SC-002/007/008, FR-015, US2/AC6, Constitution VI–VIII, `quickstart.md`: §7.
- **Open question**: What evidence from a first-time operator, club administrator, accessibility reviewer and independent reviewer will establish the human acceptance criteria for this revision?
- **Evidence**: The quickstart defines the manual checks and supplies blank result tables. The runner can exercise automated startup, keyboard and axe checks but cannot supply a first-time operator or administrator, a full manual WCAG and assistive-technology review, or independent review evidence.

### OD6: Meaning of optional Staff report text

- **Quality word**: optional progress message and failure reason.
- **Requirement**: FR-029, FR-031, FR-033; `contracts/staff-api.md`: Job endpoints.
- **Open question**: Are the request fields `message` and `failureReason` accepted for compatibility only, or should the Staff contract promise a bounded, safe use of caller-supplied context? Untrusted diagnostic text must not become a raw user-facing reason.
- **Evidence**: The Staff contract and `src/shared/platform-api/staff.v1.openapi.yaml` accept both fields without saying how they affect the stored report. In `Herberger.Platform.Api/Staff/JobEndpoints.cs`, `ProgressAsync` forwards only the progress percentage, and `ReportOutcomeAsync` derives a Platform-authored reason with `JobAttempt.FailureReasonOf` without using the supplied text. Claim renewal, failure status and idempotent outcome replay do not depend on that text.

### OD7: Version precondition for Client match archive

- **Quality word**: versioned update versus idempotent archive.
- **Requirement**: FR-007; `contracts/http-conventions.md`: Concurrency; `contracts/client-api.md`: Matches.
- **Open question**: Is match archive an intentional exception to the general `If-Match` requirement, or should a compatible future contract require a version precondition while preserving existing v1 callers?
- **Evidence**: `TeamsMatchesEndpoints.ArchiveMatchAsync` and the committed Client v1 OpenAPI accept an archive without `If-Match` and return `204` on repeats for an authorized coach. The general convention requires `If-Match` for updates to versioned records; the match update explicitly declares it but the archive operation does not.

### OD8: Club-network media latency evidence

- **Quality word**: on the club's local network.
- **Requirement**: SC-005; plan: Media performance goals.
- **Open question**: Is the disposable same-host Compose benchmark sufficient to accept media latency for this revision, or must the target club network provide a recorded result?
- **Evidence**: The Compose k6 browser benchmark passed on this runner, with playback at 158.6 ms, seek at 135.1 ms and range first byte at 34.69 ms. The runner does not have access to the club network or a deployed club stamp.

### OD9: Release qualification evidence

- **Quality word**: exact combinations tested for each release.
- **Requirement**: FR-045; Constitution IV.
- **Open question**: Which release record will provide the tested deployment combinations and separate GPU, workload and unattended Docker qualification for this revision?
- **Evidence**: `docs/platform-release-checklist.md` specifies the reporting rule, and the Platform documents make no unsupported claims. No release-specific test matrix is available in the feature artifacts or through authenticated GitHub access on the runner.

### OD10: Staff consumer acceptance evidence

- **Quality word**: container credential handoff and real SDK interaction.
- **Requirement**: US5/AC4, US7/AC2; Constitution VII.
- **Open question**: Do the Platform-side live claim and job-credential tests close this feature's acceptance checks, with the real container handoff and SDK evidence deferred to Staff implementation?
- **Evidence**: `StaffManagerContractTests.cs`, `JobCredentialIsolationTests.cs` and `AppHostSmokeTests.cs` exercise the Platform-side boundaries. The Manager and SDK are scaffolds in this checkout; the feature explicitly excludes their internal behavior, so this runner cannot demonstrate actual handoff or make the real SDK call.

### OD11: Scope of analysis results visible to administrators

- **Quality word**: results visible.
- **Requirement**: FR-033, FR-013; `contracts/management-api.md`: Analyses.
- **Open question**: Is the administrative inventory of artifact kinds and sizes sufficient, or must administrators be able to inspect some artifact content without gaining desktop Client coaching or video-review features?
- **Evidence**: Management `AnalysesEndpoints.cs` returns artifact metadata and `AnalysisDetails.tsx` displays kind and size, not content. The Management contract promises club-wide workflow status and the Client contract exposes the actual result streams. FR-013 keeps video review in the Client.

### OD12: Full integration-suite execution evidence

- **Quality word**: full automated suite passes.
- **Requirement**: Constitution VII; plan: Testing; T127.
- **Open question**: Which clean, complete integration run establishes acceptance for this revision? Focused checks do not replace the full-suite gate.
- **Evidence**: The full .NET integration run produced no test result before it was stopped after more than 11 minutes on the convergence runner. The output did not identify an individual failing test. The other suites and targeted checks provide separate evidence.

### OD13: Coach-visible status between job attempts

- **Quality word**: failure state with a reason and the next available action.
- **Requirement**: US4/AC4, FR-030, FR-033; `contracts/client-api.md`: Analyses.
- **Open question**: Does US4/AC4 refer only to terminal analysis failure, or should the Client also show a safe indication that an attempt failed and will be retried, without marking the analysis failed while attempts remain?
- **Evidence**: `JobCoordinator.cs` returns a retrying detection job to `waiting` and leaves a retrying render at `rendering`. `AnalysisWorkflow.cs` persists the coach-visible failure reason when the retries are exhausted. The detection and render cases in `AnalysisWorkflowTests.cs` verified both the intermediate stages and terminal failure. The Client contract defines stage and failure reason but does not define an intermediate retry indicator.

### OD14: Stored outcome replay after analysis withdrawal

- **Quality word**: repeated outcome report after withdrawal.
- **Requirement**: US5/AC6, FR-029/031, `contracts/staff-api.md`: Credential lifetime.
- **Open question**: Does the replay exception for an already reported outcome survive subsequent withdrawal of its analysis, or is withdrawal an unconditional credential cutoff even for replay? An attempt with no previously reported outcome has nothing to replay.
- **Evidence**: US5/AC6 includes a withdrawn job in the scenario with a duplicate-report exception. FR-029 and the Staff credential-lifetime table say withdrawal ends access; `GetAttemptByCredentialQuery.sql` excludes withdrawn analyses before `StaffCredentialHandler.cs` checks whether an ended attempt has a stored outcome.

### OD15: Client logout credential

- **Quality word**: authenticated session operation.
- **Requirement**: FR-002/003/006; `contracts/client-api.md`: Session; `contracts/http-conventions.md`: Authentication.
- **Open question**: Should Client logout explicitly permit revocation with the refresh token alone after the access token expires, or require a current bearer token as well? The latter would change what the published v1 endpoint accepts.
- **Evidence**: `contracts/client-api.md` requires a bearer token outside sign-in but does not state a logout exception. Client `AuthEndpoints.cs` calls `RevokeRefreshTokenCommand` with the presented refresh token and returns 204 whether or not it was valid; `client.v1.openapi.yaml` declares no bearer requirement for logout. `ClientAuthContractTests.Logout_revokes_only_the_presented_device` exercises the refresh-token route. This is separate from the browser cookie and antiforgery decision in OD3.

## Round log

- 2026-12-26 · Phase 88 · gaps 2 · settled 0 · new open decisions 0
- 2026-12-26 · Phase 89 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-26 · Phase 90 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-26 · Phase 91 · gaps 1 · settled 4 · new open decisions 0
- 2026-12-26 · Phase 92 · gaps 1 · settled 5 · new open decisions 0
- 2026-12-26 · Phase 93 · gaps 1 · settled 5 · new open decisions 0
- 2026-12-26 · Phase 94 · gaps 1 · settled 5 · new open decisions 0
- 2026-12-26 · Phase 95 · gaps 1 · settled 5 · new open decisions 1
- 2026-12-26 · Phase 96 · gaps 1 · settled 6 · new open decisions 0
- 2026-12-26 · Phase 97 · gaps 1 · settled 7 · new open decisions 0
- 2026-12-26 · Phase 98 · gaps 1 · settled 8 · new open decisions 0
- 2026-12-26 · Phase 99 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-26 · Phase 100 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-26 · Phase 101 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 102 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 103 · gaps 2 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 104 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 106 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 105 · gaps 2 · settled 4 · new open decisions 0
- 2026-12-27 · Phase 107 · gaps 1 · settled 1 · new open decisions 0
- 2026-12-27 · Phase 108 · gaps 2 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 109 · gaps 2 · settled 4 · new open decisions 0
- 2026-12-27 · Phase 110 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 111 · gaps 2 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 112 · gaps 2 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 113 · gaps 3 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 114 · gaps 2 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 115 · gaps 3 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 116 · gaps 2 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 117 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 118 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 119 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 120 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 121 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 122 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 123 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 124 · gaps 1 · settled 1 · new open decisions 0
- 2026-12-27 · Phase 125 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 126 · gaps 1 · settled 1 · new open decisions 0
- 2026-12-27 · Phase 127 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 128 · gaps 1 · settled 0 · new open decisions 0
- 2026-12-27 · Phase 129 · gaps 1 · settled 1 · new open decisions 0
- 2026-12-27 · Phase 130 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 131 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 132 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 133 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 134 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 135 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 136 · gaps 1 · settled 1 · new open decisions 0
- 2026-12-27 · Phase 137 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 138 · gaps 1 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 139 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-27 · Phase 140 · gaps 1 · settled 38 · new open decisions 0
- 2026-12-27 · no tasks · gaps 0 · settled 2 · new open decisions 1
- 2026-12-27 · Phase 141 · gaps 1 · settled 4 · new open decisions 1
- 2026-12-27 · no tasks · gaps 0 · settled 3 · new open decisions 1
- 2026-12-27 · Phase 142 · gaps 2 · settled 1 · new open decisions 1
- 2026-12-27 · Phase 143 · gaps 1 · settled 2 · new open decisions 1
- 2026-12-27 · Phase 144 · gaps 5 · settled 2 · new open decisions 0
- 2026-12-27 · Phase 145 · gaps 6 · settled 6 · new open decisions 3
- 2026-12-28 · Phase 146 · gaps 2 · settled 5 · new open decisions 1
- 2026-12-28 · Phase 147 · gaps 1 · settled 5 · new open decisions 1
- 2026-12-28 · Phase 148 · gaps 1 · settled 5 · new open decisions 0
- 2026-12-28 · Phase 149 · gaps 2 · settled 5 · new open decisions 1
- 2026-12-28 · no tasks · gaps 0 · settled 3 · new open decisions 1
- 2026-12-28 · Phase 150 · gaps 2 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 151 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 152 · gaps 3 · settled 4 · new open decisions 0
- 2026-12-28 · Phase 153 · gaps 2 · settled 4 · new open decisions 0
- 2026-12-28 · Phase 154 · gaps 1 · settled 3 · new open decisions 1
- 2026-12-28 · Phase 155 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 156 · gaps 2 · settled 3 · new open decisions 1
- 2026-12-28 · Phase 157 · gaps 3 · settled 2 · new open decisions 0
- 2026-12-28 · Phase 158 · gaps 1 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 159 · gaps 3 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 160 · gaps 2 · settled 0 · new open decisions 0
- 2026-12-28 · Phase 161 · gaps 1 · settled 0 · new open decisions 0
- 2026-12-28 · Phase 162 · gaps 3 · settled 4 · new open decisions 0
- 2026-12-28 · Phase 163 · gaps 2 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 164 · gaps 3 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 165 · gaps 6 · settled 3 · new open decisions 0
- 2026-12-28 · Phase 166 · gaps 1 · settled 6 · new open decisions 0
