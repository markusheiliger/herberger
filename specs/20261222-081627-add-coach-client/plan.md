# Implementation Plan: First Coach Client

**Branch**: `main` (actual checkout; Spec Kit feature ID: `20261222-081627-add-coach-client`) | **Date**: 2026-12-22, updated 2026-12-27 for the spec's clarifications | **Spec**: [spec.md](spec.md)

**Input**: [Feature specification](spec.md) and supplied workbench, lightbox, and light/dark scenario layouts.

## Summary

Build a live Electron and React desktop Client for club connection, email/password sign-in, assigned-team match review, match creation, editing and archiving, queued video upload and analysis, and a notification-email setting. Use a packaged local workbench, a restricted preload bridge, and main-process Platform access. Render both themes from one workbench layout. The existing Platform stays authoritative; provider sign-in, detection-result views and the other deferred mockup controls are not represented as working features. All text comes from one English string catalog with regional formatting, and main keeps a local, privacy-restricted diagnostic log.

## Technical Context

**Language/Version**: TypeScript in strict mode with React 19; Node.js 24 LTS for build tooling. Pin the selected supported Electron release and the dependency graph in `package-lock.json`; runtime Node and Chromium are those bundled with Electron.

**Primary Dependencies**: Electron, React and Vite. Reuse the repository's ESLint/Prettier, Vitest/Testing Library, Playwright and axe patterns without importing the Management Web UI. Use Electron Forge to package the compiled app for the current host; no publishing or signing service is required for local qualification.

**Storage**: Platform only for durable data. Club origin, credentials, transfer handles, workbench preferences, and cached responses are transient; no persistent web storage, crash upload, password storage, or offline media library. The only local file the Client writes is the rotating diagnostic log in the OS application log folder (at most five 1 MiB files, fixed fields, no club data).

**Testing**: Vitest unit and component tests; Client consumer contract suite against the shared OpenAPI descriptions; Playwright Electron integration; live smoke against the existing Platform and native window/assistive technology qualification on each claimed target.

**Target Platform**: [Architecture targets](../../docs/Herberger-Fundamental-Architecture.md#runtime-operating-systems): Windows 11 x64, two latest Ubuntu Desktop LTS releases x64, and the two latest stable macOS majors on the architectures each supports. Record exact tested combinations; untested combinations remain targets only.

**Project Type**: Desktop app in the existing Client building block; no Platform or Staff deployment changes.

**Performance Goals**: Visible action acknowledgment within 100 ms; local actions complete within 1 s; longer work keeps showing progress. Keep media streaming and upload memory bounded by a part or stream buffer, not file size. Measure the actual feedback frame and completion under the quickstart conditions with the `measure:performance` script; automated tests check only that feedback and progress appear, using simulated time, and assert no timing thresholds.

**Constraints**: Verified HTTPS only, readiness gate intact, current versioned Client contract only, no direct storage, no renderer access to tokens or arbitrary remote content, and no new Club discovery or recovery endpoints. Meet WCAG 2.2 AA and preserve the WB-01/WB-03–08 placement and narrow-width restore semantics down to a minimum window of 1024 × 640 logical pixels. English interface text from one catalog; numbers, dates and times in the OS regional format.

**Scale/Scope**: One club, one signed-in coach, one desktop window and one active playback source at a time; paginated match/video/analysis lists; one transferring upload at a time with further uploads queued in start order across matches, paused on session loss and resumed only for the same member. Match preparation and online review only.

## Constitution Check

*Gate evaluated before research; re-evaluated against the Phase 1 artifacts. Pass for design; implementation and release evidence remains required.*

| Principle | Before design | After design and required evidence |
|---|---|---|
| I. Component Boundaries | Client-only; Platform owns club data and work. | No additional backend or storage authority. Verify the [consumption contract](contracts/platform-consumption.md) and imports stay within Client/shared. |
| II. Platform-Enforced Access | Protected data only through the Platform over HTTPS. | Verify authoritative denial for unassigned/revoked members, verified TLS, no token exposure, session invalidation, no media access outside the selected authorized context, paused uploads never resuming for another member, and no credentials or club data in the diagnostic log. |
| III. Explicit Persistence and Deployment | No changes to migrations, database, object store, or deployment services. | Readiness must reject an uninitialized club before credentials are submitted. Test against the existing readiness gate and confirm no runtime changes to deployment or initialization. |
| IV. Qualified Support Claims | Architecture combinations are targets only. | Package and test on exact OS/architecture combinations before claiming support; record native chrome/media results separately. |
| V. Reviewable Compliance | Identify affected interfaces, boundaries, and quality checks. | Link contracts and validation scenarios to [spec.md](spec.md); this plan implements selected technologies and does not choose an open architecture technology. |
| VI. Code Quality | Follow repository formatting and TS lint/type patterns. | Keep domain rules, UI, and runtime adapters separate; CI runs lint, typecheck, build and tests, including the no-literal-text rule. Require independent human review; surface non-recoverable failures to the coach and record their category in the diagnostic log. |
| VII. Testing Standards | Plan deterministic automation for each changed behavior. | Use fixture tests for branches and a real disposable Platform for compatibility and denial; no public provider or internet dependencies for test behavior. Keep the existing Platform suites in CI. |
| VIII. User Experience Consistency | Adopt the supplied wireframes and shared UX conventions. | [Workbench contract](contracts/workbench.md), both theme screenshots, axe and manual keyboard/focus review cover placement, feedback, and access, including menus, confirmations, Settings and the minimum window. Domain terms come from the single string catalog. |
| IX. Performance Requirements | 100 ms acknowledgment and 1 s local action budgets. | Measure visible timing, exercise byte-range streaming and bounded upload behavior, page collections and stop stale/background activity. |

## Project Structure

### Documentation (this feature)

```text
specs/20261222-081627-add-coach-client/
├── spec.md
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── platform-consumption.md
│   └── workbench.md
└── tasks.md                      # Future /speckit-tasks output
```

### Source Code (repository root)

```text
src/
├── shared/platform-api/          # Existing Platform-owned contracts, consumed unchanged
└── client/
    ├── package.json              # Client build, lint and test commands and desktop workspace
    ├── package-lock.json
    ├── apps/desktop/             # Electron main/preload, React entry, Vite and packaging configuration
    ├── packages/domain/          # Pure Client state and rules
    ├── packages/ui/              # Client-only workbench, lightbox, task surfaces and the English string catalog
    └── tests/
        ├── unit/                 # State, layout, transport logic and component behavior
        ├── contract/             # Platform contract and Client bridge boundary
        ├── integration/          # Electron journeys, accessibility and live Platform smoke
        └── measure/              # Performance measurement for release qualification, not a test suite
```

**Structure Decision**: Use the existing [Client folders](../../src/client/README.md). Bundle the app, UI/domain source, and runtime dependencies into the desktop build before packaging; do not make a new cross-component library or install Client dependencies in the Platform. Desktop packaging/signing configuration stays in `apps/desktop`.

**Delivery order**: Establish tooling and the shared desktop/lightbox foundation; deliver club connection and session isolation; deliver assigned-team review with real media and analysis; complete responsive workbench behavior, menus, minimum window and both themes; add match creation, editing and archiving, the upload queue with pause and confirmation, and the analysis request; add Settings and the diagnostic log; then qualify accessibility, performance, and packaged hosts. The string catalog and regional formatting are part of the foundation so no screen is written with literal text. Parties can verify each user story against the relevant fixture without requiring another story's writes.

## Complexity Tracking

No constitutional exceptions or new services. The diagnostic log is local evidence for Principle VI, not durable club data, so it does not move authority from the Platform; its fixed-field logger is the simplest way to guarantee it cannot hold credentials or club data. The in-process media adapter is necessary because native video elements do not supply a Platform bearer header; it keeps tokens out of the renderer without introducing a local network server or buffering whole media files.
