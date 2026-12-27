# Contract: Coach Workbench and Lightboxes

[Spec](../spec.md) | [State model](../data-model.md) | [UX conventions](../../../docs/ux-conventions.md)

Treat the supplied **Herberger Shared Wireframe** and **Shared Lightbox Dialog Wireframe** as structural references. Use the paired **Connect to a club**, **Sign in**, and **Match review** layouts to compare hierarchy and arrangement in both themes. Mock address, fictional data, skeleton shapes, sample proportions and dashed placeholders are annotation, not UI content or acceptance criteria. The live Platform and the confirmed first-release scope govern which controls actually appear.

## Workbench mapping

| Area | Desktop behavior |
|---|---|
| WB-01 | File, Edit, View, Help left-aligned; a usable drag region; compact Navigationbar, Panel, Sidebar controls in order; native minimize/maximize/close or macOS traffic lights. Use the host safe area and don't add WB-02 or a global launcher. Keep View accessible when compact toggles cannot fit. Menu contents, and nothing else: **File** New match, Upload video, Change club, Sign out, Exit (each disabled with its reason when it does not apply); **Edit** Undo, Redo, Cut, Copy, Paste, Select all for the focused text field; **View** Show/Hide Navigationbar, Panel and Sidebar, and the theme; **Help** About Herberger (Client version) and Open log folder. Menus are keyboard operable and announce disabled entries. |
| WB-03/04 | A stable Activity rail and activity-scoped navigation share one rounded outline; the rail stands alone when Navigationbar is hidden. Match selection is visible and keyboard-accessible, and each match shows its title and, when set, its kickoff in regional format. The bottom order is user badge (only signed in), separator, direct theme toggle, and Settings. Settings opens a surface with one labelled switch for notification emails; it shows the Platform's value, a pending state while saving, and restores the previous value with a message on failure. No other settings appear. |
| WB-05/-T | Central attached task tabs and bounded content: match identity (title and kickoff), media area, transport controls, and task-local actions including Edit match and Archive match. No period selector or presentation action. Video letterboxes, retains native colors and draws the approved all-white viewer mark within the media bounds, not in the file. The mark is constant across viewers and themes. Reproduce the soccer-ball disc with lowercase `h` cutout and the `erberger` wordmark; the reference halo-to-disc ratio is 2.5 to 74 at its reference size. |
| WB-06/-T | Attached contextual Sidebar showing match, selected video, selected analysis, actual stage and overlay availability. It does not show a labels panel, detection results or separate generation/detector states. |
| WB-07/-T | Attached bottom Panel for Timeline and Uploads. Timeline follows the current rendition; seeking is keyboard accessible. Uploads lists the selected match's uploads with their state (Queued with position, Transferring with progress, Paused, Finalizing, Submitted with inspection state, Failed, Cancelled) and Cancel or Retry where they apply. No Labels tab. |
| WB-08 | Separate full-width status surface. Distinguish Not connected, connected and signed out, and signed-in review context using actual address, selection, and task state; show the number of transferring and queued uploads across all matches while any exist; no fictional club name or save summary. |

Each scrollable body and tab strip owns its overflow. Keep the app shell stationary; scrolling does not hide the menu or status bar. Match outer insets and horizontal/vertical gutters. Use distinct rounded center, Sidebar, and Panel surfaces with tabs inside; no wrapper around the two center surfaces. Scope non-within-area overlays at the application layer, not inside a scroll container.

## Layout state and keyboard

- Pane controls publish a stable name, requested pressed state and a focus/hover next-action cue. View mirrors the requested action (`Show`/`Hide` plus pane name). Both paths expose temporary suppression in text and to assistive technology. A Hide action on a suppressed pane cancels its pending restore.
- Fit requested panes at usable sizes without sacrificing the central minimum. Suppress Sidebar before Navigationbar; recover requested columns in reverse order when they fit. Panel uses its own height budget. Start with a 48 px rail and usable minima of 360 px center width, 180 px Navigationbar width, 220 px Sidebar width and 112 px Panel group height (logical pixels, excluding gutters and borders where appropriate). Use default desired side widths of 240/264 px and Panel height of 152 px, clamped to available usable space; verify at boundaries rather than deriving thresholds from screenshots. The window's minimum content size is 1024 × 640 logical pixels; at that size the title bar, Activity bar, center with transport controls, Panel and status bar remain usable with both side columns suppressed.
- Clamp the rendered size without changing the remembered size except on deliberate drag/key resize. Focusable separators expose orientation, current value and usable bounds; Left/Right for side widths and Up/Down for panel height move the separator in that direction. If a selected separator disappears, transfer focus to its toggle or View. Provide non-color selection, logical tab/arrow behavior and a skip-to-content control.

## Connect and Sign in

- Center the shared lightbox over a muted workbench body and status bar. Leave host controls usable; block workbench menus/layout actions and background focus while the dialog is open. Keep labels, action row and status usable at narrow sizes and larger text. Do not use diagram dashes as focus markers.
- Connect shows title, one Club address field, help for an optional port, a non-color progress/error region, Cancel and default Continue. After a successful readiness check, open Sign in and move focus to its first field. Cancel disarms in-flight results and restores focus to the entry action or next logical control.
- Sign in shows the connected address, Email and Password, Cancel and default Sign in. Change club is available only signed out and idle. During a pending sign-in, keep Cancel operable and disable competing actions. Cancelling leaves the coach signed out with a reachable Sign in action; a failure stays in the dialog and restores retry. No provider or recovery buttons.
- Use the direct Light/Dark toggle with a stable accessible name, exposed state, next-action cue and visible focus. Use actual contrast and persistent shape/text cues for current and disabled controls; do not recolor video or the viewer mark.

## Match dialogs and confirmations

All use the shared lightbox composition, focus rules and right-grouped actions above, with text from the string catalog.

- **New match / Edit match**: Title (required, at most 200 characters) and an optional Kickoff date and time in regional format with a clear action; default Create or Save. Pending submission disables competing actions; a failure keeps the input. On an edit conflict, the dialog shows the current values from the Platform next to the coach's input and offers Save again.
- **Archive match**: names the match, states that running analyses are withdrawn and its media hidden, and, when present, how many uploads will be cancelled; actions Cancel (default) and Archive. The match leaves the list only after the Platform confirms.
- **Sign out / Exit with uploads**: states how many uploads are transferring or queued and that they will be cancelled; actions Keep working (default) and Sign out or Exit. Declining changes nothing.
- **Exit / Change club with paused uploads**: shown while uploads are paused after a session could not be renewed; states how many paused uploads will be cancelled; actions Keep uploads (default) and Exit or Change club. Declining keeps them paused and leaves the window or the club unchanged.
