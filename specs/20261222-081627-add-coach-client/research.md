# Research: First Coach Client

## R1. Toolchain, packaging and local application origin

**Decision**: Use the selected Electron + React/TypeScript/Vite stack and a Client-owned npm lockfile. Build renderer, preload, and main separately; package only the compiled desktop app and required metadata with Electron Forge, keeping packaging config in `apps/desktop`. Use the same packaged local application origin for development qualification and the shipped build; dev iteration may rebuild and relaunch without exposing a remote or development-server page to the bridge. Select a supported stable Electron version when creating the lockfile and qualify that exact version.

**Rationale**: This preserves the [architecture](../../docs/Herberger-Fundamental-Architecture.md#selected-implementation-details) and the existing [source layout](../20261221-190308-src-building-blocks/contracts/layout.md). One local origin avoids relying on privileged renderer exceptions in development. Packaging a build generated from the same source as tests gives a reproducible launch path.

**Alternatives considered**: Loading the Platform Web UI into Electron would reverse component responsibilities; embedding a development HTTP renderer in the production trust model is unnecessary; adopting a second UI component framework is not needed for this workbench.

Sources: [Electron security](https://www.electronjs.org/docs/latest/tutorial/security), [Electron packaging](https://www.electronjs.org/docs/latest/tutorial/tutorial-packaging), [Forge package](https://www.electronforge.io/cli#package).

## R2. Platform authority and session lifecycle

**Decision**: Canonicalize a valid club address to one HTTPS origin in main. Call the existing unauthenticated readiness interface, then the documented email/password endpoint, then `/me`. Pin each operation to its submitted origin and reject redirects. Hold access and rotating refresh credentials only in main memory; serialize renewal and require a matching connection/session generation before accepting results. Clear the renderer view and revoke local media grants immediately on sign-out or session loss. POST the captured refresh token to logout on the original origin and report an unconfirmed remote sign-out separately.

**Rationale**: The Platform has no separate club discovery, provider catalog, or Client recovery interface. The origin is the honest pre-authentication club identifier; readiness is available without sending credentials. A single renewal protects rotating tokens from concurrent consumption. Cancellation and generation checks protect transitions even when a response was already in flight.

**Alternatives considered**: Reminding users of a previous club, persisting refresh tokens, and importing management login/recovery are out of scope. An HTTPS handshake alone does not establish that the club Platform is ready.

Sources: [Client API](../20261221-210832-herberger-platform/contracts/client-api.md), [HTTP conventions](../20261221-210832-herberger-platform/contracts/http-conventions.md), [published OpenAPI](../../src/shared/platform-api/client.v1.openapi.yaml).

## R3. Desktop chrome and workbench rendering

**Decision**: Use hidden title-bar style with native Window Controls Overlay on Windows/Linux and hidden-inset title bar with host traffic lights on macOS. Place the in-app menu, drag region and optional layout buttons inside the host chrome safe space; only the drag region is draggable. Implement the central-column layout with intrinsic size constraints, a pure reducer for requested/effective geometry, and semantic tabs and separators. Use one token set per theme and a shared native dialog element for modal focus and inertness, while leaving host-owned controls available.

**Rationale**: The supplied workbench explicitly has no desktop WB-02. Keeping native controls and renderer layout separate covers host behavior without emulating window management. Distinguishing desired and rendered sizes prevents temporary constraints from becoming preferences.

**Alternatives considered**: Frameless custom min/max/close controls would abandon host behavior; a standard standalone title bar plus a menu/header row would add the forbidden WB-02. Independent screen implementations would duplicate modal and layout rules.

Sources: [Electron title bars](https://www.electronjs.org/docs/latest/tutorial/custom-title-bar), [custom window interactions](https://www.electronjs.org/docs/latest/tutorial/custom-window-interactions), [shared UX conventions](../../docs/ux-conventions.md).

## R4. Authenticated playback and access checks

**Decision**: Register a secure standard streaming app protocol before Electron is ready and bind its handler to the same ephemeral session as the app window. Use a sandboxed renderer, context isolation, no Node integration, restrictive CSP, and an allowlisted preload. Main creates one opaque, session- and selection-bound media grant; the local `<video>` source resolves only to the associated authorized video or overlay endpoint. Stream the verified HTTPS response without buffering the entire body, preserving range semantics, and use only main-held credentials. Stop playback on a denied or failed read and recheck the selected rendition while playing, including buffered playback.

**Rationale**: A `<video>` element cannot attach the Platform bearer header itself. Main can bridge the existing Platform range contract without revealing credentials or media URLs to the renderer or starting a local listening service. Native media controls and accessibility benefit from retaining a real media element.

**Alternatives considered**: Fetching and exposing whole-file blobs violates streaming and scales memory with file size; a loopback HTTP proxy introduces another listener and boundary. Direct media URLs would require a new Platform token delivery contract.

Sources: [Electron protocol](https://www.electronjs.org/docs/latest/api/protocol), [sandbox](https://www.electronjs.org/docs/latest/tutorial/sandbox), [HTTP media reads](../20261221-210832-herberger-platform/contracts/http-conventions.md#media-reads).

## R5. Mutations, transfer recovery and analysis

**Decision**: Main owns a short-lived native file selection and a session-wide upload queue. Exactly one upload transfers at a time; others wait as `queued` in start order, across matches, and a selection change never cancels or pauses them. The transferring upload sends the Platform's numbered parts sequentially with progress based on acknowledged bytes. Resume interrupted transfers by reading acknowledged part numbers; reconcile uncertain completion using the contract's idempotent completion. Do not retry match-create, match-edit or analysis-request automatically after an uncertain result: refresh the relevant record or list before offering another submit. Use paged match-scoped reads and explicit pending-work refresh or bounded polling only for the current context.

When the session cannot be renewed, main pauses the queue: it stops the transferring part, keeps upload IDs, acknowledged parts and file handles in main memory only, tagged with the member ID from `/me`, and shows nothing protected in the renderer. After a sign-in in the same running Client, the queue resumes only if `/me` returns the same member ID; any other member, a club change or quitting cancels every paused upload (`DELETE` per upload session, best effort, reported as unconfirmed when it fails) and releases the file handles. Sign-out and quitting with transferring or queued uploads first ask for confirmation in the shared lightbox; confirming cancels them the same way, declining keeps the session and queue unchanged. Quitting and Change club with paused uploads also ask first, stating how many paused uploads will be cancelled; confirming cancels them as above, declining keeps them paused and the window or club unchanged.

Match editing sends `PATCH /matches/{matchId}` with `title` and `kickoffAt` only (omitting `notes`, which the Client neither shows nor changes) and the `If-Match` version from the latest read. A `409 conflict` means the match changed: re-read it, show the latest values next to the coach's kept input and let the coach submit again with the new version. Archiving sends `POST /matches/{matchId}/archive` after the confirmation; because the Platform returns `204` for an already archived match, an uncertain outcome may be repeated safely. Only after `204` does the Client remove the match from the list, clear its review content and cancel that match's transferring or queued uploads.

**Rationale**: This uses the existing transfer, version and archive contracts and prevents duplicate writes from a lost response. A single transferring upload bounds memory and bandwidth and keeps progress honest; tagging paused uploads with the member ID keeps one member's work out of another member's session. Inspection and analysis are distinct downstream work with their own Platform state, not Client-managed jobs.

**Alternatives considered**: Parallel uploads or parallel parts add complexity with no throughput requirement. Saving upload handles across application restart or adding an offline write queue would contradict the first-release scope. Overwriting with a fresh `If-Match` after a conflict would silently discard another person's change. Cancelling uploads before the archive is confirmed would lose them when the archive fails.

Sources: [Platform upload conventions](../20261221-210832-herberger-platform/contracts/http-conventions.md#upload-sessions), [Client API](../20261221-210832-herberger-platform/contracts/client-api.md), [published OpenAPI](../../src/shared/platform-api/client.v1.openapi.yaml).

## R6. Evidence strategy

**Decision**: Use Vitest/Testing Library for deterministic state and component checks, Electron Playwright for real-renderer journeys and seek behavior, and axe plus manual keyboard and screen-reader review. Exercise Platform cases against a disposable test instance with trusted TLS. Verify native chrome and packaging separately on each target; run browser automation with Chromium sandboxing enabled on a suitable runner.

**Rationale**: Browser-only tests cannot prove the desktop bridge, media protocol, or native title-bar interaction. Electron support in Playwright is experimental; deterministic UI fixtures, pinned versions, and live compatibility checks cover different failure modes.

**Alternatives considered**: Running everything against a live seeded club would obscure deterministic failure handling and timing measurement; fixture-only automation cannot establish integration with the existing Platform or native support.

Source: [Playwright Electron](https://playwright.dev/docs/api/class-electron).

## R7. Interface text and regional formatting

**Decision**: Keep every user-facing string, accessible name and announcement in one typed English catalog in `packages/ui`, referenced by key; components never contain literal text. Format numbers, byte sizes, dates, times and durations with `Intl` using the operating system's regional locale, which main reads once at start and passes to the renderer. Kickoff is entered and shown in local time and sent as an ISO 8601 instant. Enforce the catalog with a lint rule that rejects literal JSX text and string accessible-name props outside the catalog, and with a unit test that every key used exists.

**Rationale**: English is the only release language, but a single catalog makes another language a translation rather than a rewrite, and the lint rule keeps that true without a person checking. The regional locale is what coaches expect for dates and numbers even in an English interface.

**Alternatives considered**: An i18n framework with runtime language switching adds dependencies and states with no second language to serve. Using the interface language for formatting would show US dates to every coach.

Sources: [Electron app locale](https://www.electronjs.org/docs/latest/api/app#appgetsystemlocale), [Intl.DateTimeFormat](https://developer.mozilla.org/docs/Web/JavaScript/Reference/Global_Objects/Intl/DateTimeFormat).

## R8. Diagnostic log

**Decision**: Main writes a JSON-lines diagnostic log to the operating system's application log folder (`app.getPath('logs')`), rotating across at most five files of 1 MiB each and deleting the oldest first. The logger accepts only an enumerated event type (connection, request, upload, error) with allowlisted fields: operation name, outcome status, HTTP status class or code, duration, error category and local timestamp. It has no free-text or object parameter, so credentials, tokens, club addresses, email addresses, titles, file names, IDs and other club data cannot be written. Nothing is uploaded. Help > Open log folder opens the folder with the operating system's file manager.

**Rationale**: Without crash upload, a local log is the only diagnostic evidence; restricting the logger's input type makes the privacy rule a property of the code that a unit test can check, instead of relying on redaction. Excluding the club address keeps the rule that no club address survives a restart.

**Alternatives considered**: A general-purpose logger with redaction can leak new fields by default. Deleting the log at quit would lose the evidence the log exists for.

Source: [Electron app paths](https://www.electronjs.org/docs/latest/api/app#appgetpathname).

## R9. Menus, window size, quitting and Settings

**Decision**: The in-app WB-01 menus are rendered by the renderer and dispatch typed commands through the preload bridge. File holds New match, Upload video, Change club, Sign out and Exit, each disabled with its reason when it does not apply; Edit invokes the focused text field's undo, redo, cut, copy, paste and select all through main's `webContents` editing methods; View holds pane Show/Hide and the theme; Help holds About Herberger (Client and Electron versions) and Open log folder. Create the window with a minimum content size of 1024 × 640 logical pixels. Main intercepts window close and app quit: while uploads are transferring, queued or paused it cancels the close, asks the renderer to show the confirmation lightbox, and quits only after confirmation. Change club with paused uploads shows the same confirmation before the address form is submitted. Settings reads `notificationEmailsEnabled` from `/me` and changes it with `PATCH /me/notification-settings`; the switch shows the confirmed value and reverts with an explanation when the change fails.

**Rationale**: Renderer menus keep WB-01 identical on every host and testable in Playwright; main owns editing and quitting because only it can act on the window. 1024 × 640 holds the 48 px rail, the 360 px center minimum and the Panel's height budget with both side columns suppressed. A single Platform-backed switch gives Settings a real purpose without inventing preferences.

**Alternatives considered**: Native application menus differ per host and conflict with the hidden title bar. A smaller minimum would break the center minimum. Showing Settings as a disabled entry would keep a visible control that never works.
