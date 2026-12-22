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

**Decision**: Main owns a short-lived native file selection and sends the Platform's numbered parts sequentially with progress based on acknowledged bytes. Resume interrupted transfers by reading acknowledged part numbers; reconcile uncertain completion using the contract's idempotent completion. Do not retry match-create or analysis-request automatically after an uncertain result: refresh the relevant list before offering another submit. Use paged match-scoped reads and explicit pending-work refresh or bounded polling only for the current context.

**Rationale**: This uses the existing transfer contract and prevents duplicate writes from a lost response. Inspection and analysis are distinct downstream work with their own Platform state, not Client-managed jobs.

**Alternatives considered**: Parallel part upload adds complexity with no v1 throughput requirement. Saving upload handles across application restart or adding an offline write queue would contradict the first-release scope.

Source: [Platform upload conventions](../20261221-210832-herberger-platform/contracts/http-conventions.md#upload-sessions).

## R6. Evidence strategy

**Decision**: Use Vitest/Testing Library for deterministic state and component checks, Electron Playwright for real-renderer journeys and seek behavior, and axe plus manual keyboard and screen-reader review. Exercise Platform cases against a disposable test instance with trusted TLS. Verify native chrome and packaging separately on each target; run browser automation with Chromium sandboxing enabled on a suitable runner.

**Rationale**: Browser-only tests cannot prove the desktop bridge, media protocol, or native title-bar interaction. Electron support in Playwright is experimental; deterministic UI fixtures, pinned versions, and live compatibility checks cover different failure modes.

**Alternatives considered**: Running everything against a live seeded club would obscure deterministic failure handling and timing measurement; fixture-only automation cannot establish integration with the existing Platform or native support.

Source: [Playwright Electron](https://playwright.dev/docs/api/class-electron).
