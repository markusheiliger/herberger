# Performance checks

These opt-in checks run against a running test stamp on the club's local network. They are
separate from `dotnet test` and the default Playwright suite.

| Check | Metric and budget |
|---|---|
| Playwright: create and archive a team through the Management Web UI | Actual click to visible pending or final feedback: max 100 ms. Click to visible success: p95 at most 1 s, per action (FR-016, SC-006). |
| Playwright: start playback and seek | Play to first presented frame with playback started; seek to `seeked` and a presented frame within 250 ms of the target on the video timeline. Max 2 s for each wall-clock measurement (SC-005). |
| k6 `management-ui.js` | Sign-in and Management HTTP reads: p95 below 1 s. Not a browser or write-completion metric. |
| k6 `media-range.js` | HTTP range waiting time (`http_req_waiting`, first byte): p95 below 500 ms, separate from decoded playback and seek. |

## Run

Use a **disposable test stamp** with the built Management UI, a test administrator, a coach
assigned to a team and an accepted video of that team. The browser creates and archives 20
uniquely named teams per run; those archived rows remain on the stamp. Use a representative
fast-start H.264 rendition at least 30 seconds long and at least 10 frames per second. Keep
the video, the stamp data/load, and the runner/network comparable between runs.

From the repository root, install the UI dependencies and browser:

```powershell
npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci
npm --prefix src/platform/src/Herberger.Platform.ManagementUi exec -- playwright install chromium
```

Set the following environment variables with test credentials:

```powershell
$env:HERBERGER_URL = 'https://club.example'
$env:HERBERGER_ADMIN_EMAIL = '<administrator email>'
$env:HERBERGER_ADMIN_PASSWORD = '<administrator password>'
$env:HERBERGER_COACH_EMAIL = '<coach email>'
$env:HERBERGER_COACH_PASSWORD = '<coach password>'
$env:HERBERGER_VIDEO_ID = '<accepted video id>'
```

Run the browser checks and k6 baselines separately to avoid competing loads:

```powershell
npm --prefix src/platform/src/Herberger.Platform.ManagementUi exec -- playwright test --config src/platform/src/Herberger.Platform.ManagementUi/playwright.performance.config.ts
k6 run src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/management-ui.js
k6 run src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/media-range.js
```

For a self-signed development certificate set `HERBERGER_INSECURE_TLS=true`. For k6 only,
`VUS` defaults to 5 and `DURATION` to `2m`. Keep TLS verification enabled for trusted certificates.

The browser runs unthrottled, measures 20 samples per operation and reports p95 and max in
milliseconds. Each playback sample starts with a fresh media load (browser HTTP cache disabled),
then seeks to a deterministic point between 70% and 95% of the video. Playwright and k6 exit
nonzero on budget failure. While checks run, monitor Platform memory with `docker stats`; it
should stay under 1 GiB (R16). Record the measurements and tested conditions in the pull
request without claiming support for untested combinations.
