# Feature Specification: First Coach Client

**Feature Branch**: `main` (specification authored in the current checkout; no feature branch created)

**Created**: 2026-12-22

**Status**: Ready

**Input**: First desktop Client for coaches, using the supplied Herberger shared workbench and lightbox wireframes and the light/dark Connect to a club, Sign in, and Match review layouts. Confirmed scope: a live Client using the current Platform contract, not a fictional-data prototype or a Platform expansion.

## Dependencies

- [Herberger Platform](../20261221-210832-herberger-platform/spec.md): Client API, readiness, HTTP media-read and upload contracts, and a running Platform that serves them
- [Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md): `src/client` layout the Client is built in

## Clarifications

### Session 2026-12-27

- Q: When a coach opens a different match while a video upload for the current match is still transferring, what happens to that upload? → A: It keeps transferring; the Uploads view lists the selected match's uploads, and the status bar shows the number of active uploads across all matches.
- Q: What happens to uploads still transferring when the coach signs out, the session can no longer be renewed, or the Client is closed? → A: Sign-out and closing ask for confirmation while uploads are active, and confirming cancels them; a session that cannot be renewed pauses them, and they resume if the same coach signs in again in the running Client, otherwise they are cancelled.
- Q: When the coach starts more than one upload, how many transfer at the same time? → A: One at a time; further uploads wait as Queued in the order they were started.
- Q: Which languages must the Client's interface text support in this first release? → A: English only, with every user-facing string in one catalog and numbers and dates formatted for the operating system's region, ready for more languages later.
- Q: Should the Client keep a diagnostic log on the coach's computer, and what may it contain? → A: Yes: a local, size-capped rotating log of connection, request, upload and error events with operation, status, timing and error category only; no credentials, tokens, email addresses, titles or other club data. Help offers to open its folder; nothing is sent anywhere.
- Q: Which commands do the File, Edit and Help menus contain in this release? → A: File: New match, Upload video, Change club, Sign out, Exit, each available only when it applies; Edit: standard text editing (undo, redo, cut, copy, paste, select all); View: pane toggles and theme; Help: About Herberger with the version, and Open log folder.
- Q: Besides the title, what can the coach enter when creating a match? → A: An optional kickoff date and time, shown in the match list and the match context.
- Q: Can coaches archive a match in this release? → A: Yes, from the match context, after a confirmation that names the match and explains that running analyses are withdrawn and its media hidden; the match leaves the list only after the Platform confirms.
- Q: What is the smallest window size the Client must remain fully usable at? → A: 1024 × 640; the window cannot be made smaller.
- Q: What happens when the coach archives a match that still has uploads transferring or queued? → A: The archive confirmation also states how many uploads will be cancelled; they are cancelled once the Platform confirms the archive.
- Q: Can coaches edit a match's title and kickoff time after creating it? → A: Yes, from the match context; the change shows only after the Platform confirms it, and if the match changed in the meantime the Client shows the latest values, keeps the coach's input and lets them apply it again.
- Q: Should Settings let the coach turn the Platform's notification emails on or off? → A: Yes; Settings shows one switch for notification emails, loaded from the Platform; a change shows as saved only after the Platform confirms it, and a failure restores the previous value with an explanation.
- Q: Should the Client show an analysis's detection results in this release? → A: No; detection results are explicitly deferred, and the Client shows only the overlay video.
- Q: When uploads are paused because the session expired, should closing the Client or changing club ask for confirmation before cancelling them? → A: Yes; closing the Client and changing club ask for confirmation when paused uploads exist, stating how many will be cancelled, and declining keeps them paused.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Connect to a club and sign in (Priority: P1)

As a coach, I can connect to my club and sign in so I can work with my assigned teams without leaving a signed-in session on the device.

**Why this priority**: No club data should be shown until a club is reachable and the coach is authorized.

**Independent Test**: Launch the desktop Client against a test club; connect, sign in, sign out, switch clubs, and restart without opening a match.

**Acceptance Scenarios**:

1. **Given** a fresh launch, **When** I enter a club-supplied address and continue, **Then** I see progress and, if the club is ready, an email/password sign-in dialog identifying that address; no match data or user badge appears before sign-in.
2. **Given** an invalid address, an untrusted connection, an unavailable or unready club, or rejected credentials, **When** the attempt fails, **Then** the affected dialog tells me what happened and how to retry without implying that I am connected or signed in.
3. **Given** a pending connection or sign-in, **When** I cancel, **Then** no later result can activate that attempt, and I can start again; a cancelled sign-in leaves me connected but signed out.
4. **Given** a signed-in session, **When** I sign out or the session can no longer be renewed, **Then** club content and the user badge disappear and I can sign in to the same club again. **When** I change clubs while idle and signed out, **Then** the old connection is cleared before attempting the new one and is not restored on failure. A full restart returns to Not connected with no recalled address.

---

### User Story 2 - Review a match and its analysis (Priority: P2)

As a coach, I can browse my assigned teams, open a match, watch its accepted video online, and see the state of analysis so I know what is ready to review.

**Why this priority**: Match review is the coach's main reason to open the Client.

**Independent Test**: Start with a signed-in coach assigned to one team with a match, an accepted video, and analysis in multiple stages; review the match without creating or changing any data.

**Acceptance Scenarios**:

1. **Given** assigned teams and a paginated match list, **When** I choose a team, load more matches, and open one, **Then** the Navigationbar identifies my selection, the center opens its review tab, and the Sidebar and Panel reflect that match rather than the previous one.
2. **Given** an accepted match video, **When** I select it, play, pause, seek using the timeline, or change speed or volume, **Then** the video and visible playback state agree. A pending or rejected video, lost connection, or lost access does not present an apparently playable video.
3. **Given** analyses exist for more than one video, **When** I select a video and browse its analyses, **Then** I see the available stages and can select an analysis and view its available overlay video without mistaking unfinished or failed work for a completed result.
4. **Given** no assigned teams, matches, videos, analyses, or available overlays, **When** I reach the corresponding view, **Then** I see an explicit empty or unavailable state with an applicable next action, not fictional data or stale content.

---

### User Story 3 - Adapt the desktop workbench (Priority: P2)

As a coach, I can adjust the workbench and light or dark theme so I can keep the review controls and video usable in the space I have.

**Why this priority**: The shared shell is the basis for the three supplied layouts and must remain usable when space is limited.

**Independent Test**: Open the desktop shell in both themes and use a representative match to exercise the layout controls, splitters, overflow, and modal keyboard behavior.

**Acceptance Scenarios**:

1. **Given** the review layout, **When** I hide or show any of the three optional areas using its title-bar toggle or View action, **Then** the center gets the released space, the two commands agree on requested visibility, and the Activity bar remains reachable.
2. **Given** both side columns are requested, **When** I narrow and widen the window through both fit thresholds, **Then** the Sidebar is suppressed first and the Navigationbar second, they return in reverse order when they fit, and the Panel is unaffected by width pressure. A manually hidden area stays hidden.
3. **Given** the keyboard alone, **When** I resize a focused divider, scroll overflowing content, switch themes, or open and dismiss a lightbox, **Then** focus remains evident and reachable, the relevant size and selection are announced, and video proportions and colors are preserved.

---

### User Story 4 - Prepare a match and request analysis (Priority: P3)

As a coach, I can create and edit a match for an assigned team, upload a match video, request analysis once the video is accepted, and archive a match I no longer need, so I can prepare new material for review.

**Why this priority**: It closes the coaching loop using the existing Platform capabilities without depending on a team-wide media library or new processing features.

**Independent Test**: Start with a signed-in coach and an assigned team; create a match, upload a video, wait for the test club to accept it, and request analysis without relying on preloaded match content.

**Acceptance Scenarios**:

1. **Given** a selected assigned team, **When** I create an ad hoc match with a title and, optionally, a kickoff date and time, **Then** the match appears in that team's list only after the Platform confirms creation; a failed submission preserves editable input and explains what to do next.
2. **Given** a selected match, **When** I upload a video, **Then** the Uploads view shows it as Queued while another upload transfers, then its progress, and lets me cancel a queued or active upload or retry a failed one; transfer completion is not presented as acceptance. Pending inspection, acceptance, and rejection are distinct.
3. **Given** an accepted video, **When** I request analysis, **Then** I see the Platform-confirmed analysis and its current stage. For an ineligible video or rejected request, I see the reason and no new analysis is implied.
4. **Given** a selected match, **When** I archive it and confirm, **Then** the match leaves the team's list and its review content is cleared once the Platform confirms; cancelling the confirmation or a failed archive leaves the match unchanged and, on failure, explains what to do next.
5. **Given** a selected match, **When** I edit its title or kickoff and save, **Then** the change appears once the Platform confirms it; if someone changed the match meanwhile, I see the latest values with my input kept and can apply it again.

### Edge Cases

- An optional port must be between 1 and 65535; omitted ports use 443. Other schemes, embedded credentials, non-root paths, queries, fragments, and malformed inputs are rejected before contacting the club.
- An unready club or interrupted connection is retryable, not an offline workspace. A stale response after cancellation, club change, sign-out, or selection change cannot replace the current state or repopulate cleared content.
- A loss of team access during playback or a data request clears the affected protected content and explains that access is no longer available.
- A tab strip, long title, or oversized media frame must not widen the shell. If a focused divider disappears, focus moves to an available layout control, or to View if needed.
- Selecting another match does not cancel or pause an active upload; it leaves the Uploads view but stays counted in the status bar until it finishes, fails, or is cancelled from its match's Uploads view.
- An edit to a match that changed since it was loaded never overwrites the other change; the coach sees the latest values and decides whether to apply their input again.
- Archiving a match with active or queued uploads states how many will be cancelled; they are cancelled only once the Platform confirms the archive, so a failed archive leaves them running.
- Sign-out or closing with active uploads asks for confirmation; declining keeps the session and uploads unchanged. Closing or changing club with paused uploads asks for confirmation stating how many will be cancelled; declining keeps them paused. A paused upload never resumes for a different member.
- A cancelled upload, a completed transfer with pending inspection, and a rejected video are distinct outcomes; none enables playback or analysis until the Platform accepts the video.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The Client MUST start Not connected, offer Connect to club, and show no match workspace or signed-in identity. It MUST accept a hostname with optional port or an HTTPS origin with optional port and root slash, validate the address, verify the secure connection, and reach Sign in only after the club reports ready. No club address, credentials, or session tokens may survive a full restart.
- **FR-002**: The Sign in lightbox MUST show the connected club address, labeled email and password fields, and a distinct default Sign in action. Pending attempts MUST show progress, prevent competing submissions or club changes, and allow cancellation; failed or cancelled sign-in MUST allow another attempt. The Client MUST NOT offer provider sign-in or password recovery that it cannot perform against the current contract.
- **FR-003**: The Client MUST expose Change club only when idle and signed out, clear the old context on submission of the replacement address, and remain Not connected after a failed switch. Sign-out MUST clear the local session and task context and request Platform sign-out; if the request fails, the Client MUST disclose that remote sign-out could not be confirmed. When a session cannot be renewed, the Client MUST clear protected content and return to Sign in for the club retained for the running session.
- **FR-004**: The desktop WB-01 title bar MUST show File, Edit, View, and Help in that order, retain host-owned window controls and usable drag space, and offer the three compact layout toggles separately from the menus. File MUST offer New match, Upload video, Change club, Sign out and Exit, each disabled when it does not apply; Edit MUST offer undo, redo, cut, copy, paste and select all for text fields; View MUST offer the pane Show/Hide actions and the theme; Help MUST offer About Herberger with the Client version and Open log folder. Menus MUST NOT contain other entries in this release. The Client MUST NOT add a WB-02 application header or a global quick-navigation field. WB-03 MUST show accessible Matches, Media, and Analysis activities and place the signed-in user badge, separator, direct Light/Dark toggle, and Settings entry in that order at the bottom. Settings MUST show one switch for the signed-in member's notification emails, loaded from the Platform; a change MUST show as saved only after the Platform confirms it, and a failed change MUST restore the previous value and explain what to do next. WB-08 MUST summarize current connection and task state; task errors MUST also appear where recovery is possible.
- **FR-005**: The workbench MUST follow the supplied WB area relationships: WB-03/WB-04 share a rounded surface, with a standalone Activity bar rail when WB-04 is hidden; WB-05, WB-06 and WB-07 each have a separate rounded surface with its own attached tab strip; WB-08 has its own full-width rounded surface. Use consistent outer insets and gutters, independent area scrolling and confined tab overflow, no shell-wide scrollbar, and no content behind the title bar or status bar.
- **FR-006**: The Client MUST independently show, hide and resize Navigationbar (WB-04), Panel (WB-07 and its tabs), and Sidebar (WB-06 and its tabs). Title-bar controls MUST appear in that order; View MUST offer equivalent Show/Hide actions even when the compact controls overflow. Both paths MUST distinguish a requested area temporarily hidden for lack of width from an explicitly hidden area, with text and accessible state. Dividers MUST support dragging and the relevant arrow keys, expose current size and usable bounds, preserve usable center space, and restore each area's last usable user-set size when possible without overwriting it on a temporary clamp. Width suppression MUST hide Sidebar before Navigationbar and restore requested areas in reverse order; it MUST NOT hide the Panel or Activity bar. The window MUST NOT be resizable below 1024 × 640 logical pixels, and at that size the title bar, Activity bar, center with its playback controls, Panel and status bar MUST remain usable.
- **FR-007**: Connect and Sign in MUST use the shared lightbox composition in both themes: muted workbench body and status bar, left-aligned title, content in the middle, and right-grouped actions with an identifiable default. Modal focus MUST stay in the dialog while open, except for operating-system window controls, and return to the opener or next logical control on dismissal. The Client MUST NOT reproduce dashed diagram notation as styling or use color alone for focus, active states, progress, or errors.
- **FR-008**: The Matches activity MUST list only assigned teams and Platform-returned matches, support loading additional match pages, and open a match in the center. The Media and Analysis activities MUST remain scoped to the current match, provide an explicit prompt to select a match when none is selected, and show the actual match video and analysis lists rather than club-wide libraries. Visible match context, timeline, uploads, media, and analysis MUST update when the selected match changes.
- **FR-009**: The center MUST show match context, the selected accepted video, and controls for play, pause, seek, speed, and volume. The Timeline panel MUST reflect current playback time and support seeking. Online video and available overlay playback MUST preserve aspect ratio and audio behavior of the selected rendition without recoloring footage on theme change. The viewer mark MUST be the non-personal, visible white Herberger mark shown in the layout guidance (soccer-ball disc with lowercase `h` cutout followed by `erberger`), with no hidden or per-viewer marking.
- **FR-010**: Match context MUST show available analyses for the selected video with the Platform's actual stages and explicitly identify the selected analysis and available playable overlay. Of an analysis's artifacts, the Client MUST show only the overlay video; detection results are not shown in this release. The Client MUST NOT invent separate detector, generation, period, or baseline publication states. It MUST show pending, empty, unavailable, denied, and failed states in the affected surface with an applicable next action. Replacing the selection or losing access MUST stop showing the old protected content.
- **FR-011**: The Client MUST let a coach create a match for an assigned team with a required title and an optional kickoff date and time, entered and shown in local time, and upload a video to the selected match. The match list and match context MUST show the kickoff when it is set. The match context MUST offer Edit match for the title and kickoff; an edit MUST show only after the Platform confirms it, and when the match changed since it was loaded, the Client MUST show the latest values, keep the coach's unsaved input and let the coach apply it again. The match context MUST offer Archive match, which asks for confirmation naming the match and stating that its running analyses are withdrawn and its media hidden, together with the number of its active or queued uploads that will be cancelled; the match MUST leave the list, its content MUST be cleared, and those uploads MUST be cancelled, only after the Platform confirms the archive. It MUST provide observable transfer progress, cancel and retry, distinguish upload completion from inspection, and report Platform rejection with a recovery action. Only one upload MUST transfer at a time; further uploads MUST wait as Queued in the order they were started, and a queued upload MUST be cancellable before it starts. Active (transferring or queued) uploads MUST continue when the coach selects another match; the Uploads view lists the selected match's uploads, and WB-08 shows the number of active uploads across all matches. While uploads are active, sign-out and closing the Client MUST ask for confirmation, and confirming MUST cancel them. When the session cannot be renewed, active uploads MUST pause; they resume only if the same coach signs in again in the running Client and are cancelled when another member signs in, the club changes, or the Client closes. While uploads are paused, closing the Client and Change club MUST ask for confirmation stating how many paused uploads will be cancelled; declining MUST keep them paused. It MUST let a coach request analysis of accepted video and distinguish submission pending, Platform-acknowledged work, and failure. The Client MUST NOT report a write as saved before the Platform acknowledges it.
- **FR-012**: The Client MUST support both light and dark themes through the direct Activity bar toggle, use the shared UX conventions, and meet WCAG 2.2 AA for changed surfaces. Interactive controls MUST have accessible names and visible focus, labels and errors MUST be announced, and core workflows MUST be usable with keyboard alone. User-facing text, including accessible names and announcements, MUST be English for this release and come from one string catalog rather than being written into individual screens; numbers, dates, times and durations MUST be formatted for the operating system's region.
- **FR-013**: Club data, access, media, and durable work state MUST remain Platform-owned. The Client MUST use the established Platform interfaces over verified HTTPS, authenticate protected operations, keep access and rotating refresh credentials in memory only, and neither access storage directly nor implement an offline data mode. User-facing errors MUST explain the failure and next step without exposing credentials, stack traces, internal identifiers, or other members' data. The Client MUST keep a local diagnostic log of connection, request, upload and error events that records only the operation, outcome status, timing and error category; it MUST NOT record credentials, tokens, club addresses, email addresses, team or match titles, file names, or other club data. The log MUST rotate within a fixed total size, removing the oldest entries first, MUST NOT be sent anywhere, and Help MUST offer to open its folder.

### Key Entities *(include if feature involves data)*

- **Club connection**: The selected club origin and its readiness state for the running Client.
- **Coach session**: The signed-in member's identity and current access to assigned teams at that club.
- **Team and match**: A team visible to the coach and one of its fixtures, identified in the workbench by its title, its kickoff date and time when set, and available context.
- **Video and upload**: A match recording with an inspection state and, when accepted, an online playback rendition; an upload tracks the transfer separately from inspection.
- **Analysis and artifact**: Platform-owned processing of an accepted video and its resulting material, including an overlay video when available.
- **Workbench state**: Current activity, tabs, selections, theme, requested panes, and remembered sizes for the running Client.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In a walkthrough with five first-time coaches given a ready test club address and credentials, at least four connect, sign in and start an accepted video for an assigned match within two minutes without assistance.
- **SC-002**: In each supported flow in the release qualification scenario, interactive actions acknowledge input visibly within 100 ms. Local actions such as changing theme or toggling a pane complete within one second; work still pending after one second shows ongoing progress until it succeeds, fails, or is cancelled.
- **SC-003**: In both themes, a keyboard-only walkthrough completes connection, sign-in, match selection, play/pause, seeking, pane show/hide and resizing, and dialog dismissal without losing focus, using a pointer, or relying on color to understand state. The window passes wide, Sidebar-suppressed, and both-side-columns-suppressed checks with View still reachable, including at the minimum size of 1024 × 640.
- **SC-004**: Against a test club, all qualification cases for invalid/untrusted/unready connections, cancellation with a late result, failed club switch, expired session, unassigned-team access and full restart show no protected data outside the authorized session; none falsely indicates success.
- **SC-005**: One end-to-end live test creates an ad hoc match, uploads an eligible video, distinguishes inspection from transfer, requests analysis, and displays its actual stage. A second run with a rejected video never enables playback or analysis for it.

## Assumptions

- **Authority and dependencies**: This affects the Client only. Use the existing [Platform Client contract](../20261221-210832-herberger-platform/contracts/client-api.md) and [readiness contract](../20261221-210832-herberger-platform/contracts/operations.md#readiness); do not change the Platform, Management Web UI, Staff Manager, Staff Containers, or initialization. Verify consumed contracts and access denials against a test Platform, including rejection of operations before readiness and outside assigned teams. Claim only the exact operating system and CPU combinations actually qualified.
- **Design references**: The supplied Herberger shared wireframe defines WB regions; the shared lightbox defines composition. The Connect, Sign in, and Match review light/dark pairs guide visual hierarchy and task placement. Use their approved rules, not fictional copy, illustrative proportions, or proposal-only controls. Apply the repository's [UX conventions](../../docs/ux-conventions.md).
- **First-release layout defaults**: Modal coverage is the workbench body and status bar; app menus and layout actions cannot operate behind a modal, while native window controls stay available. Light is the initial theme, and theme and pane preferences need only last for the running Client. Settings offers only the notification-email switch in this release and must not imply other settings are available.
- **Explicitly deferred**: Provider discovery and sign-in, password recovery, a season selector, multi-period and synchronized multi-camera review, augment and separate generation status, personal labels, team-wide media library, full presentation mode, offline playback, additional interface languages, detection-result views, and club administration. Omit inoperative mock controls rather than simulating these features. A match video is not a team-wide library item, and ordinary overlay playback is not an augment view.
