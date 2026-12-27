# Tasks: First Coach Client

**Input**: Design documents from `specs/20261222-081627-add-coach-client/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Included. The constitution (Principle VII) requires automated tests for every behavior change and contract tests for every consumed Platform interface. Write each story's tests first and confirm they fail before implementing.

**Organization**: Tasks are grouped by user story so each story can be implemented and tested on its own. All paths are relative to the repository root.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on incomplete tasks)
- **[Story]**: The user story the task belongs to (US1 to US4)

## Path Conventions

The Client is one building block under `src/client` ([plan](plan.md#project-structure)): Electron main, preload and renderer in `src/client/apps/desktop/src/{main,preload,renderer,shared}`, pure state and rules in `src/client/packages/domain/src`, React surfaces and the string catalog in `src/client/packages/ui/src`, tests in `src/client/tests/{unit,contract,integration}`, and the performance measurement script in `src/client/tests/measure`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Client toolchain, workspace and CI steps

- [ ] T001 Create the Client npm workspace in src/client/package.json with workspaces `apps/desktop`, `packages/domain` and `packages/ui`, the scripts `lint`, `typecheck`, `build`, `test:unit`, `test:contract`, `test:e2e`, `test:live`, `measure:performance`, `start` and `package` from [quickstart §1–2](quickstart.md), and a committed src/client/package-lock.json pinning one supported stable Electron release ([research R1](research.md#r1-toolchain-packaging-and-local-application-origin))
- [ ] T002 [P] Add strict TypeScript configuration in src/client/tsconfig.base.json and per-workspace tsconfig.json files in src/client/apps/desktop, src/client/packages/domain and src/client/packages/ui
- [ ] T003 [P] Configure ESLint and Prettier in src/client/eslint.config.js and src/client/.prettierrc.json following src/platform/src/Herberger.Platform.ManagementUi/eslint.config.js (typescript-eslint, react-hooks, jsx-a11y), plus a rule that rejects literal JSX text and literal accessible-name props in src/client/packages/ui/src and src/client/apps/desktop/src/renderer outside the string catalog ([research R7](research.md#r7-interface-text-and-regional-formatting))
- [ ] T004 [P] Configure Vitest projects for unit (jsdom) and contract tests in src/client/vitest.config.ts
- [ ] T005 [P] Configure Playwright for Electron with `e2e` and `live` projects and axe in src/client/playwright.config.ts
- [ ] T006 Configure Electron Forge and separate Vite builds for main, preload and renderer in src/client/apps/desktop/forge.config.ts, src/client/apps/desktop/vite.main.config.ts, src/client/apps/desktop/vite.preload.config.ts and src/client/apps/desktop/vite.renderer.config.ts, loading only the bundled local origin in development and packaged builds ([research R1](research.md#r1-toolchain-packaging-and-local-application-origin))
- [ ] T007 Replace the placeholder steps in src/client/actions/prepare/action.yml (Node.js 24, `npm ci`), src/client/actions/build/action.yml (`lint`, `typecheck`, `build`) and src/client/actions/test/action.yml (`test:unit`, `test:contract`, `test:e2e` under a virtual display on Linux with the Chromium sandbox enabled), each runnable on its own
- [ ] T008 [P] Update src/client/README.md, src/client/apps/desktop/README.md, src/client/packages/domain/README.md, src/client/packages/ui/README.md and src/client/tests/README.md to describe the code that now exists and the commands that build, test and package it

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Security boundary, Platform transport, text catalog, logging and the shared shell that every story uses

**⚠️ CRITICAL**: No user story work can begin until this phase is complete

- [ ] T009 [P] Create the typed English string catalog and its lookup helper in src/client/packages/ui/src/strings/en.ts and src/client/packages/ui/src/strings/index.ts, with a unit test in src/client/tests/unit/strings.test.ts that fails when a referenced key is missing ([research R7](research.md#r7-interface-text-and-regional-formatting))
- [ ] T010 [P] Implement regional formatting of numbers, byte sizes, dates, times and durations with `Intl`, and conversion of a local kickoff date and time to and from an ISO 8601 instant (`data-model.md` Team and match.kickoff), in src/client/packages/domain/src/format.ts with tests in src/client/tests/unit/format.test.ts
- [ ] T011 [P] Implement the diagnostic logger with the fixed fields of `data-model.md` Diagnostic log entry (timestamp, event type, operation, outcome status, HTTP status, duration, error category), JSON-lines files in `app.getPath('logs')`, rotation at five 1 MiB files removing the oldest first, and no free-text or object parameter, in src/client/apps/desktop/src/main/diagnostics/log.ts with tests in src/client/tests/unit/diagnostic-log.test.ts that prove rotation and that no other field can be written ([research R8](research.md#r8-diagnostic-log))
- [ ] T012 Create the main entry and secure window in src/client/apps/desktop/src/main/index.ts and src/client/apps/desktop/src/main/window.ts: sandboxed renderer, context isolation, no Node integration, restrictive CSP, denied navigation, window creation and permissions, hidden title bar with Window Controls Overlay or macOS traffic lights ([research R3](research.md#r3-desktop-chrome-and-workbench-rendering)), a minimum content size of 1024 × 640 (the Workbench invariant in `data-model.md`: window content never smaller than 1024 × 640 logical pixels), and the OS regional locale passed to the renderer
- [ ] T013 Define the typed bridge contract in src/client/apps/desktop/src/shared/bridge.ts, expose it from src/client/apps/desktop/src/preload/index.ts, and validate owning window, frame, local origin and payload shape for every call in src/client/apps/desktop/src/main/ipc.ts, with no generic fetch, filesystem, shell or IPC access ([platform consumption, local boundary](contracts/platform-consumption.md#local-application-boundary))
- [ ] T014 Implement the Platform HTTP transport in src/client/apps/desktop/src/main/platform/http.ts: origin pinning, rejected redirects, verified TLS only, per-request cancellation and deadlines, Problem classification (`403` and sensitive `404` as access lost), sanitized errors, and a request event to the T011 logger without URLs, bodies or identifiers
- [ ] T015 Generate Client types from src/shared/platform-api/client.v1.openapi.yaml into src/client/apps/desktop/src/main/platform/types.ts with a `generate:api` script in src/client/package.json, and add the schema-validation helper src/client/tests/contract/openapi.ts that checks fixtures and requests against the published operations
- [ ] T016 [P] Implement generation-guarded request scopes for connection, session and selection that drop stale results in src/client/packages/domain/src/scopes.ts with tests in src/client/tests/unit/scopes.test.ts
- [ ] T017 Build the workbench shell with WB-01 title-bar region, WB-03 rail, WB-04 to WB-08 surfaces and per-theme tokens in src/client/packages/ui/src/workbench/Shell.tsx and src/client/packages/ui/src/theme/tokens.ts, mounted from src/client/apps/desktop/src/renderer/main.tsx ([workbench contract](contracts/workbench.md#workbench-mapping))
- [ ] T018 [P] Implement the shared lightbox (native dialog, inert background, focus trap except host controls, focus return, right-grouped actions with an identifiable default) in src/client/packages/ui/src/lightbox/Lightbox.tsx with tests in src/client/tests/unit/lightbox.test.tsx
- [ ] T019 [P] Create the deterministic HTTPS Platform fixture with a controlled trust root, scripted responses, out-of-order replies and access loss in src/client/tests/integration/fixtures/platform-fixture.ts and the Electron launch helper in src/client/tests/integration/fixtures/app.ts

**Checkpoint**: Foundation ready; user stories can now proceed

---

## Phase 3: User Story 1 - Connect to a club and sign in (Priority: P1) 🎯 MVP

**Goal**: A coach connects to a ready club, signs in and out, changes clubs and controls notification emails, with no protected data before sign-in or after a restart.

**Independent Test**: Against the fixture, connect, sign in, toggle notification emails, sign out, switch clubs and restart without opening a match.

### Tests for User Story 1

- [ ] T020 [P] [US1] Unit tests for club address validation and canonicalization (hostname or HTTPS origin, port 1 to 65535, default 443, rejected schemes, credentials, paths, queries and fragments; `data-model.md` Club connection.canonical HTTPS origin) in src/client/tests/unit/address.test.ts
- [ ] T021 [P] [US1] Contract tests for `GET /health/ready`, `POST /auth/token`, `GET /me`, `POST /auth/refresh`, `POST /auth/logout` and `PATCH /me/notification-settings`, including single-flight renewal, rotation races, sign-out overlapping renewal, and no tokens in renderer output or the diagnostic log, in src/client/tests/contract/session.contract.test.ts
- [ ] T022 [P] [US1] Electron tests for keyboard-only connect and sign-in, cancellation with a late result, invalid, untrusted and unready clubs, rejected credentials, sign-out, failed renewal, failed club switch, restart without recalled address, and the Settings switch saving and restoring on failure, in both themes with axe, in src/client/tests/integration/connect-signin.spec.ts

### Implementation for User Story 1

- [ ] T023 [P] [US1] Implement address parsing and canonicalization (`data-model.md` Club connection.canonical HTTPS origin) in src/client/packages/domain/src/connection/address.ts
- [ ] T024 [US1] Implement the connection state machine with generations and cancellation (`data-model.md` Club connection.phase) in src/client/packages/domain/src/connection/connection.ts
- [ ] T025 [US1] Implement the readiness check that requires `200` with `status: ready` before credentials are sent in src/client/apps/desktop/src/main/platform/readiness.ts
- [ ] T026 [US1] Implement the main-process session service (token request, `/me`, single-flight renewal, logout with unconfirmed-revocation reporting, credentials in memory only, and retention of the lost session's member ID per `data-model.md` Coach session.member ID) in src/client/apps/desktop/src/main/session/session.ts
- [ ] T027 [US1] Implement the renderer session state and protected-state invalidation on sign-out, failed renewal and club change in src/client/packages/domain/src/session/session.ts
- [ ] T028 [P] [US1] Build the Connect lightbox (address field, port help, progress and error region, Cancel and default Continue) in src/client/packages/ui/src/connect/ConnectDialog.tsx
- [ ] T029 [P] [US1] Build the Sign in lightbox (connected address, Email, Password, Cancel and default Sign in, Change club only when idle and signed out) in src/client/packages/ui/src/connect/SignInDialog.tsx
- [ ] T030 [US1] Show Not connected, connected and signed out, and signed-in states in the status bar in src/client/packages/ui/src/workbench/StatusBar.tsx
- [ ] T031 [US1] Build the Activity bar bottom group (user badge only when signed in, separator, direct Light/Dark toggle, Settings) in src/client/packages/ui/src/workbench/ActivityBar.tsx
- [ ] T032 [US1] Implement the notification setting (`data-model.md` Coach session.notificationEmailsEnabled) in src/client/apps/desktop/src/main/session/notification-settings.ts and its Settings surface with one switch, pending state and failure restore in src/client/packages/ui/src/settings/SettingsView.tsx

**Checkpoint**: User Story 1 is functional and testable on its own (MVP)

---

## Phase 4: User Story 2 - Review a match and its analysis (Priority: P2)

**Goal**: A signed-in coach browses assigned teams and matches, plays an accepted video and reviews analyses and overlays without stale or unauthorized content.

**Independent Test**: With a fixture coach assigned to one team that has a match, an accepted video and analyses in several stages, review the match without writing any data.

### Tests for User Story 2

- [ ] T033 [P] [US2] Contract tests for `GET /teams`, `GET /teams/{teamId}/matches`, `GET /matches/{matchId}`, `GET /matches/{matchId}/videos`, `GET /videos/{videoId}`, `GET/HEAD /videos/{videoId}/playback`, `GET /matches/{matchId}/analyses`, `GET /analyses/{analysisId}` and `GET/HEAD /artifacts/{artifactId}`, including pagination, `206`/`416`, stream cancellation and media-grant misuse, in src/client/tests/contract/review.contract.test.ts
- [ ] T034 [P] [US2] Unit tests for selection scoping, polling policy and playback source switching (`data-model.md` Playback and media grant.selected source) in src/client/tests/unit/review.test.ts
- [ ] T035 [P] [US2] Electron tests for choosing a team, loading more matches, opening a match with its kickoff shown, play, pause, seek, speed and volume, selecting analyses and an overlay, empty and unavailable states, and access lost while buffered, in src/client/tests/integration/review.spec.ts

### Implementation for User Story 2

- [ ] T036 [P] [US2] Implement team and match reads with cursor paging (`data-model.md` Team and match.title, Team and match.kickoff) in src/client/apps/desktop/src/main/platform/matches.ts
- [ ] T037 [P] [US2] Implement video reads with Platform inspection states and unknown states shown as unavailable (`data-model.md` Match video.inspection state) in src/client/apps/desktop/src/main/platform/videos.ts
- [ ] T038 [P] [US2] Implement analysis reads filtered by the selected video, exposing only the `overlay-video` artifact (`data-model.md` Analysis and artifact.stage, Analysis and artifact.artifact IDs/kinds/sizes) in src/client/apps/desktop/src/main/platform/analyses.ts
- [ ] T039 [US2] Implement the authenticated media protocol and selection-bound grants with range forwarding, no caching and periodic access recheck at most 15 s apart, and at most one active source per window (`data-model.md` Playback and media grant.selected source, Playback and media grant.opaque grant ID; [research R4](research.md#r4-authenticated-playback-and-access-checks)) in src/client/apps/desktop/src/main/media/protocol.ts and src/client/apps/desktop/src/main/media/grants.ts
- [ ] T040 [P] [US2] Implement the pending-work polling policy (five-second start, one request per resource, stop on terminal state, access loss or navigation) in src/client/packages/domain/src/polling.ts
- [ ] T041 [US2] Implement team, match, video and analysis selection state with stale-result rejection in src/client/packages/domain/src/review/selection.ts
- [ ] T042 [P] [US2] Build the Matches navigation with Load more, kickoff in regional format and empty state in src/client/packages/ui/src/matches/MatchList.tsx
- [ ] T043 [P] [US2] Build the match-scoped Media and Analysis activities with a select-a-match prompt in src/client/packages/ui/src/media/VideoList.tsx and src/client/packages/ui/src/analysis/AnalysisList.tsx
- [ ] T044 [US2] Build the center player (match identity, video, transport controls, letterboxing, white viewer mark) in src/client/packages/ui/src/review/Player.tsx and src/client/packages/ui/src/review/ViewerMark.tsx
- [ ] T045 [US2] Build the Timeline panel with keyboard seeking in src/client/packages/ui/src/review/TimelinePanel.tsx
- [ ] T046 [US2] Build the context Sidebar (match, selected video, selected analysis, actual stage, overlay availability) in src/client/packages/ui/src/review/ContextSidebar.tsx
- [ ] T047 [US2] Implement pending, empty, unavailable, denied and failed states with next actions, and clearing of protected content on access loss, in src/client/packages/ui/src/review/ReviewStates.tsx

**Checkpoint**: User Stories 1 and 2 work independently

---

## Phase 5: User Story 3 - Adapt the desktop workbench (Priority: P2)

**Goal**: The coach shows, hides and resizes panes, switches themes and uses the menus with the keyboard, down to the minimum window size.

**Independent Test**: In both themes, exercise toggles, View actions, splitters, overflow, menus and lightbox keyboard behavior with a representative fixture match, at wide, suppressed and 1024 × 640 sizes.

### Tests for User Story 3

- [ ] T048 [P] [US3] Unit tests for the layout reducer: requested versus effective visibility, Sidebar suppressed before Navigationbar, reverse restore, clamping without changing remembered sizes, and fitting at 1024 × 640 (`data-model.md` Workbench.requested pane visibility, Workbench.remembered sizes), in src/client/tests/unit/layout.test.ts
- [ ] T049 [P] [US3] Electron tests for title-bar toggles and View parity (including overflowed toggles), both suppression thresholds, keyboard and drag resize, focus fallback when a divider disappears, menu contents and disabled entries, Edit commands on a text field, the window refusing to shrink below 1024 × 640, and theme switching with axe, in src/client/tests/integration/workbench.spec.ts

### Implementation for User Story 3

- [ ] T050 [US3] Implement the layout reducer with the minima and defaults of the [workbench contract](contracts/workbench.md#layout-state-and-keyboard) (`data-model.md` Workbench.requested pane visibility, Workbench.remembered sizes) in src/client/packages/domain/src/layout/layout.ts
- [ ] T051 [P] [US3] Build focusable splitters exposing orientation, value and bounds in src/client/packages/ui/src/workbench/Splitter.tsx
- [ ] T052 [P] [US3] Build the compact Navigationbar, Panel and Sidebar toggles with requested, suppressed and next-action states in src/client/packages/ui/src/workbench/LayoutToggles.tsx
- [ ] T053 [P] [US3] Build attached tab strips with confined overflow in src/client/packages/ui/src/workbench/TabStrip.tsx
- [ ] T054 [US3] Build the File, Edit, View and Help menus with exactly the entries of the [workbench contract](contracts/workbench.md#workbench-mapping), keyboard operation and announced disabled reasons, in src/client/packages/ui/src/menus/MenuBar.tsx, driven by the command availability model in src/client/packages/domain/src/commands.ts
- [ ] T055 [US3] Implement main-side menu commands (text editing through `webContents`, About with Client and Electron versions, Open log folder through the OS file manager, Exit routed through the quit guard) in src/client/apps/desktop/src/main/menu-commands.ts ([research R9](research.md#r9-menus-window-size-quitting-and-settings))
- [ ] T056 [US3] Apply the direct theme toggle to the token sets without recoloring video or the viewer mark in src/client/packages/ui/src/theme/ThemeProvider.tsx

**Checkpoint**: User Stories 1, 2 and 3 work independently

---

## Phase 6: User Story 4 - Prepare a match and request analysis (Priority: P3)

**Goal**: The coach creates, edits and archives matches, uploads videos through a queue that survives match changes and session loss, and requests analysis of accepted videos.

**Independent Test**: With a fixture coach and an assigned team, create a match with a kickoff, edit it (including a conflict), queue two uploads across two matches, cancel one, archive a match with a queued upload, exit with an active upload, and request analysis once a video is accepted.

### Tests for User Story 4

- [ ] T057 [P] [US4] Unit tests for the upload queue: start order, one transfer at a time, continuation across match changes, cancelling queued uploads, pause on session loss, resume only for the same member, cancellation for another member, club change, sign-out or quit, paused uploads kept when the quit or club-change confirmation is declined, and cancellation after a confirmed archive (`data-model.md` Video upload.local transfer state, Video upload.owning member ID), in src/client/tests/unit/upload-queue.test.ts
- [ ] T058 [P] [US4] Contract tests for `POST /teams/{teamId}/matches`, `PATCH /matches/{matchId}` with `If-Match` and `409`, the omission of `notes`, `POST /matches/{matchId}/archive` returning `204` when repeated, the upload session routes (start, parts, progress, complete, delete, resume after interruption) and `POST /videos/{videoId}/analyses` (`202` and `409`), in src/client/tests/contract/writes.contract.test.ts
- [ ] T059 [P] [US4] Electron tests for creating a match with a kickoff, editing with a conflict, archiving with queued uploads, upload progress, queueing, cancel and retry, sign-out and Exit confirmations with active uploads (decline keeps everything), session loss pausing uploads, Exit and Change club confirmations with paused uploads stating their count (decline keeps them paused and the window or club unchanged), and requesting analysis, in src/client/tests/integration/prepare.spec.ts

### Implementation for User Story 4

- [ ] T060 [P] [US4] Implement match create, edit and archive (`data-model.md` Team and match.title, Team and match.kickoff, Team and match.version; edits send `title` and `kickoffAt` only and keep the coach's input on `409`) in src/client/apps/desktop/src/main/platform/match-writes.ts
- [ ] T061 [P] [US4] Implement native file selection returning short-lived handles and display metadata in src/client/apps/desktop/src/main/uploads/file-selection.ts
- [ ] T062 [US4] Implement the session-wide upload queue with the states of `data-model.md` Video upload.local transfer state and one transfer at a time in src/client/apps/desktop/src/main/uploads/queue.ts
- [ ] T063 [US4] Implement part transfer with acknowledged-byte progress, resume from acknowledged parts, idempotent completion and cancel reconciliation in src/client/apps/desktop/src/main/uploads/transfer.ts
- [ ] T064 [US4] Pause the queue on failed renewal and resume or cancel it by comparing the signed-in member ID with `data-model.md` Video upload.owning member ID, releasing file handles on cancellation, in src/client/apps/desktop/src/main/uploads/session-hooks.ts
- [ ] T065 [US4] Intercept window close and app quit while uploads are transferring, queued or paused, route Sign out through the same confirmation for transferring or queued uploads, and route Change club through it while uploads are paused, stating the number of uploads to cancel and keeping paused uploads (`data-model.md` Video upload.local transfer state) when declined, in src/client/apps/desktop/src/main/quit-guard.ts with the confirmation lightbox (Keep working or Keep uploads as default) in src/client/packages/ui/src/confirm/ActiveUploadsDialog.tsx ([workbench contract](contracts/workbench.md#match-dialogs-and-confirmations))
- [ ] T066 [P] [US4] Build the New match and Edit match lightbox (required title, optional regional kickoff with clear, conflict view with kept input) in src/client/packages/ui/src/matches/MatchDialog.tsx
- [ ] T067 [P] [US4] Build the Archive match confirmation (match name, withdrawn analyses, hidden media, number of uploads to cancel, Cancel as default) in src/client/packages/ui/src/matches/ArchiveDialog.tsx
- [ ] T068 [US4] Build the Uploads panel listing the selected match's uploads with state, position, progress, Cancel and Retry, and the status-bar count of transferring and queued uploads, in src/client/packages/ui/src/uploads/UploadsPanel.tsx and src/client/packages/ui/src/workbench/StatusBar.tsx
- [ ] T069 [US4] Implement the analysis request for accepted videos (`202` as acknowledgment, refresh before resubmit after an uncertain outcome) in src/client/apps/desktop/src/main/platform/analysis-request.ts and its action in src/client/packages/ui/src/analysis/RequestAnalysis.tsx
- [ ] T070 [US4] Enable File > New match and File > Upload video only when an assigned team or match is selected, and Edit match and Archive match in the match context, in src/client/packages/domain/src/commands.ts

**Checkpoint**: All user stories are independently functional

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Live compatibility, performance, boundary hardening and packaging evidence

- [ ] T071 [P] Write the live suite in src/client/tests/integration/live/live.spec.ts with a global setup in src/client/tests/integration/live/club.ts that provisions its own disposable club without a person, per [quickstart §2](quickstart.md#2-live-platform-and-native-window): start an in-process SMTP sink on `localhost:2525` and the Platform AppHost, wait for `/health/ready`, read the first administrator's invitation from the sink and activate it with `POST /auth/invitations/{token}/activate`, invite and activate a test coach and create an assigned and an unassigned team through the Management API, and generate the accepted and rejected video fixtures with FFmpeg; when the `HERBERGER_TEST_*` variables are set, use that existing club instead. The suite covers sign-in and renewal, assigned scope, range playback, create, edit and conflict, upload with inspection, analysis request, rejected video, notification setting and archive, then scanning the diagnostic log folder for the test credentials, club address, email, titles and fixture file names
- [ ] T072 [P] Write the performance measurement script run by `measure:performance` (not part of `test:e2e` or the CI test action) that records input-to-acknowledgment frames, local action completion and peak memory while seeking and uploading into a report for the SC-002 row of [quickstart §3](quickstart.md#3-release-qualification), in src/client/tests/measure/performance.ts, and add a deterministic Electron test with simulated time that checks only that an acknowledgment appears for every action and progress keeps showing for long requests, without timing thresholds, in src/client/tests/integration/feedback.spec.ts
- [ ] T073 [P] Write boundary tests that the renderer has no generic IPC, filesystem or shell access, navigation and new windows are denied, the CSP holds, and media grants fail for another session, selection or window, in src/client/tests/contract/boundary.contract.test.ts
- [ ] T074 Add the `package` configuration for the current host and a table of qualified OS and architecture combinations (initially empty) to src/client/apps/desktop/README.md (Principle IV)
- [ ] T075 Run `npm --prefix src/client run lint`, `typecheck`, `build`, `test:unit`, `test:contract` and `test:e2e` from [quickstart §1](quickstart.md#1-build-and-automated-checks) and fix every failure in the affected files under src/client

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories
- **User Stories (Phases 3–6)**: Depend on Foundational; then in priority order (US1, then US2 and US3, then US4) or in parallel
- **Polish (Phase 7)**: Depends on the stories it covers; T075 runs last

### User Story Dependencies

- **US1 (P1)**: After Foundational; no other story
- **US2 (P2)**: After Foundational; uses a signed-in fixture session, not US1 code paths beyond the shared session service (T026)
- **US3 (P2)**: After Foundational; menus dispatch commands that US1, US2 and US4 enable, and show them disabled until those exist
- **US4 (P3)**: After Foundational; its Uploads panel and match dialogs live in the US2 match context (T041) and its Exit confirmation uses the US3 menu command (T055) and its Change club confirmation the US1 sign-in dialog (T029)

### Within Each User Story

- Tests first, and they must fail before implementation
- Domain state before main-process services, services before UI, UI before wiring

### Parallel Opportunities

- Setup: T002 to T005 and T008
- Foundational: T009, T010, T011, T016, T018 and T019
- Each story's test tasks run in parallel; [P] implementation tasks touch separate files
- After Foundational, US1, US2 and US3 can proceed in parallel

---

## Parallel Example: User Story 2

```text
Task: "Contract tests for review reads in src/client/tests/contract/review.contract.test.ts"
Task: "Unit tests for selection, polling and playback in src/client/tests/unit/review.test.ts"
Task: "Electron tests for match review in src/client/tests/integration/review.spec.ts"

Task: "Team and match reads in src/client/apps/desktop/src/main/platform/matches.ts"
Task: "Video reads in src/client/apps/desktop/src/main/platform/videos.ts"
Task: "Analysis reads in src/client/apps/desktop/src/main/platform/analyses.ts"
```

---

## Implementation Strategy

### MVP First (User Story 1)

1. Complete Phase 1 and Phase 2
2. Complete Phase 3 (US1): connect, sign in, Settings
3. Validate US1 on its own against the fixture

### Incremental Delivery

1. Setup and Foundational: secure shell, transport, string catalog and log
2. US1: connection and session (MVP)
3. US2: match review with real media and analysis
4. US3: workbench layout, menus and minimum window
5. US4: match preparation, upload queue and analysis request
6. Polish: live, performance and boundary evidence, packaging

---

## Notes

- Manual acceptance checks (the coach walkthrough of SC-001, screen-reader and native-host qualification) are reviewer steps in [quickstart §3](quickstart.md#3-release-qualification), not tasks
- [P] tasks touch different files and have no dependencies on incomplete tasks
- Commit after each task or logical group
