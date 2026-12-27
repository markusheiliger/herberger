# Quickstart: Validating the First Coach Client

[Spec](spec.md) | [Plan](plan.md) | [Workbench](contracts/workbench.md) | [Platform consumption](contracts/platform-consumption.md)

The Client commands below define the acceptance interface to be implemented with the feature; this design does not add their scripts or claim that a build exists. Run commands from the repository root.

## 1. Build and automated checks

Install Node.js 24 LTS with npm. Use a graphical session or a CI display that supports Electron's Chromium sandbox. For live checks also install .NET 10 SDK, Docker, and FFmpeg/`ffprobe` as needed by the Platform, and prepare short accepted and rejected video fixtures with no real coach/player data.

```powershell
npm --prefix src/client ci
npm --prefix src/client run lint
npm --prefix src/client run typecheck
npm --prefix src/client run build
npm --prefix src/client run test:unit
npm --prefix src/client run test:contract
npm --prefix src/client run test:e2e
```

| Suite | Expected evidence |
|---|---|
| Unit/component | Address and transition validation; cancel/late results; coordinated refresh and scope invalidation; pane fit and restore; status and keyboard semantics; upload acknowledged bytes, resume and uncertain writes; upload queue order, one transfer at a time, continuation across match changes, pause on session loss and resume only for the same member ID; kickoff local-time conversion and regional formatting; every catalog key used exists and no literal UI text (lint); the diagnostic logger accepts only its fixed fields and rotates at five 1 MiB files. |
| Consumer contract | Existing OpenAPI request/response conformance for every used operation, including pagination, Problems, `206`/`416`, upload state transitions, match edit with `If-Match` and `409`, archive `204` (also when repeated) and the notification setting. Verify least-privilege IPC and media grants, verified TLS with a controlled trust fixture, rejected redirects, and no credentials in renderer output, the diagnostic log or persistent storage. |
| Electron E2E | Keyboard-only connect/sign-in/review and return-focus scenarios; both themes with axe; View actions with toggles present or overflowed; menu contents and disabled states; window refuses to shrink below 1024 × 640 and stays usable there; native-renderer video play, pause, seek and source replacement; signed-out/reset UI; upload progress, queue and failure recovery; sign-out and Exit confirmations with active uploads; Exit and Change club confirmations with paused uploads (declining keeps them paused); create, edit (including conflict) and archive a match; Settings switch save and failure restore. Use deterministic synthetic fixtures, including an out-of-order response and access lost while video is buffered. |

## 2. Live Platform and native window

1. `test:live` provisions its own disposable club without a person: its global setup starts an SMTP sink on `localhost:2525` and the [Platform AppHost](../../src/platform/src/Herberger.Platform.AppHost/README.md#run-it), waits for `/health/ready`, activates the first administrator's invitation from the sink with `POST /auth/invitations/{token}/activate`, invites and activates a test coach, creates an assigned and an unassigned team through the Management API, and generates the accepted and rejected video fixtures with FFmpeg. For the manual walkthrough you may instead prepare a club by hand with the Management Web UI. For completed overlay verification, use a test club with a completed analysis and a playable overlay. A club without Staff can demonstrate a submitted analysis staying `waiting`, not production of an overlay.
2. Verify that the development HTTPS certificate is trusted on the test host, for example via `dotnet dev-certs https --trust` where supported, and use the exact HTTPS Platform origin shown in the dashboard. Verify `/health/ready` returns `200` with `status: ready`. Never disable certificate checks or substitute the Management UI origin. Use a second test club or an unreachable origin for switch-failure checks.
3. Optionally, to run `test:live` against an existing club instead of provisioning one, configure `HERBERGER_TEST_CLUB_URL`, `HERBERGER_TEST_COACH_EMAIL`, `HERBERGER_TEST_COACH_PASSWORD`, `HERBERGER_TEST_TEAM`, `HERBERGER_TEST_ACCEPTED_VIDEO`, and `HERBERGER_TEST_REJECTED_VIDEO` in the local test runner environment, using unique test team/name data as needed. The video values are paths to local synthetic fixtures. Do not commit credentials or echo them in logs. The live suite uses the disposable team to create uniquely named matches.

```powershell
npm --prefix src/client run test:live                           # provisions its own club
dotnet run --project src/platform/src/Herberger.Platform.AppHost  # terminal 1, for a manual walkthrough
npm --prefix src/client start                                  # terminal 2, manual walkthrough
npm --prefix src/client run package                            # package for the current host
npm --prefix src/client run measure:performance                # SC-002 timing and memory report
```

The live suite covers successful sign-in/renewal, assigned scope, accepted video range playback, a new match with a kickoff, its edit and an edit conflict, an uploaded video with pending-to-accepted inspection, an analysis request showing its actual stage, rejection of the invalid video, toggling the notification setting, and archiving the test match. Afterwards it scans the diagnostic log folder for the test credentials, club address, email, match titles and fixture file names and fails if any appear. Timing is never asserted in `test:e2e` or `test:live`; those suites check only that feedback and progress appear, using simulated time. Check denial after revocation and no sign-in on an unready or untrusted club. Use the Platform's existing [readiness and contract tests](../20261221-210832-herberger-platform/quickstart.md#2-automated-suites-principle-vii) in CI to exercise true pre-initialization and out-of-scope paths even when the manual club is already ready.

## 3. Release qualification

| Scenario | What to record |
|---|---|
| Coach walkthrough (SC-001) | On a ready test club, record time from fresh launch to starting an accepted video and whether assistance was needed. At least four of five first-time coaches finish unassisted within two minutes. |
| Feedback/performance (SC-002) | On each candidate package, record OS, CPU architecture, app/Electron versions, fixture profile and timing. Time from input to the visible acknowledgment frame (at most 100 ms) and to local completion (at most 1 s); verify longer requests keep reporting progress. Seek into a sizable video and inspect range responses and memory during playback and multipart upload; no full-file buffering. Use the report from `measure:performance` as the timing and memory evidence. |
| Workbench and accessibility (SC-003) | Run the keyboard flow in both themes at a wide width, then across both suppression thresholds and back, and at the minimum 1024 × 640 window. Check View parity, arrow/drag resize and size restore, menu contents, status/errors with a screen reader, the absence of WB-02, focus return, native window controls and aspect ratio. Compare screenshots to the supplied scenario layouts and [workbench contract](contracts/workbench.md). |
| Session and access (SC-004) | Confirm invalid/untrusted/unready failures, cancel with late response, signed-out club switch failure, expiry/revocation, loss of assignment during playback, and restart without recalled address or session. Existing native/Platform control boundaries still apply. |
| Prepare and analyze (SC-005) | Record transfer progress, queueing of a second upload, cancellation or resumption evidence, inspection separate from transfer, accepted-video request acknowledgment and actual analysis stage. A rejected video remains unplayable and cannot request analysis. |

Record each check in the results table below. A row passes only when its Result is `pass`; a release needs every row to pass for each published OS/architecture pair.

| Check | Build (app/Electron, OS, architecture) | Result (pass/fail) | Evidence (notes or report link) | Reviewer | Date |
|---|---|---|---|---|---|
| Coach walkthrough (SC-001) | | | | | |
| Feedback/performance (SC-002) | | | | | |
| Workbench and accessibility (SC-003) | | | | | |
| Session and access (SC-004) | | | | | |
| Prepare and analyze (SC-005) | | | | | |
| Native host chrome, media decode and audio | | | | | |

Only publish support for OS/architecture pairs verified with a packaged application. Record Linux display backend/session where applicable and verify native chrome and actual media decode/audio on that host; passing renderer tests does not establish native support.
