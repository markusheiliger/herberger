# Performance checks

[k6](https://k6.io/) scripts for the Platform's planning budgets (research R16). They run
against a running Compose stamp, not against the test suite's in-process host, and are not part
of `dotnet test`.

| Script | Budget |
|--------|--------|
| `management-ui.js` | 95% of authenticated Management HTTP reads complete within 1 s |
| `media-range.js` | Every authenticated range read receives its first byte within 500 ms (SC-005) |
| `media-playback.js` | The first rendered frame after playback or a seek arrives within 2 s (SC-005) |

## Run

After building `herberger-platform:ci`, run `python3 src/platform/actions/test/performance.py`
from the repository root. This starts a disposable Compose stamp and seeds the administrator,
coach, team and video using invitation mail and the Management and Client APIs. Management reads
run against the stamp; both media checks run through Toxiproxy under each R16 profile (wired
club LAN and club Wi-Fi). The resource check separately exercises two media workers and ten
distinct Staff Managers.

To run only k6 against an existing **test** stamp, use a test administrator and a coach with
access to a seekable, accepted H.264 video. Export the following settings in your shell or
provide them from a test-only credential store:

```bash
scripts=src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance
HERBERGER_URL="https://localhost:${STAMP_PORT:?}" k6 run "$scripts/management-ui.js"
# Apply each reference profile to the proxy, then run both commands for that profile.
HERBERGER_URL="https://localhost:${PROXY_PORT:?}" k6 run "$scripts/media-range.js"
HERBERGER_URL="https://localhost:${PROXY_PORT:?}" k6 run "$scripts/media-playback.js"
```

Set `HERBERGER_ADMIN_EMAIL` and `HERBERGER_ADMIN_PASSWORD` for Management and
`HERBERGER_COACH_EMAIL`, `HERBERGER_COACH_PASSWORD` and `HERBERGER_VIDEO_ID` for media.
Management accepts `VUS` (default 5) and `DURATION` (default `2m`). Playback needs a
Chromium executable with H.264 support; set `K6_BROWSER_EXECUTABLE_PATH` if it is not on
`PATH`. For an isolated stamp with a self-signed TLS certificate, set
`HERBERGER_INSECURE_TLS=true`. k6 exits nonzero when a threshold fails.

These are planning baselines for the tested stamp, not support claims.
