# Performance checks

[k6](https://k6.io/) scripts for the Platform's planning budgets (research R16). They run
against a running Compose stamp, not against the test suite's in-process host, and are not part
of `dotnet test`.

| Script | Budget |
|--------|--------|
| `management-ui.js` | 95% of Management API reads complete within 1 s; Playwright measures the full UI actions (SC-006) |
| `media-range.js` | Video range reads return their first byte within 500 ms; Chromium starts authenticated playback and seeks within 2 s each (SC-005) |
| `memory-workload.js` | Two real uploads complete intake while ten distinct registered Staff Managers poll for jobs. The Compose gate requires a successful batch from all ten between observations of the same two live FFmpeg or ffprobe processes. |

## Run

Use a disposable stamp with an activated administrator, FFmpeg, and Chromium or Chrome on the test host. The
scripts create teams through the Management API; the media script assigns the administrator as
coach, creates a match and uploads a fixture through the Client API, and waits for inspection.
Run from the repository root:

```powershell
$env:HERBERGER_URL = 'https://club.example'
$env:HERBERGER_ADMIN_EMAIL = '<administrator email>'
$env:HERBERGER_ADMIN_PASSWORD = '<administrator password>'
k6 run src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/management-ui.js

$env:HERBERGER_VIDEO_FILE = Join-Path (Get-Location) 'performance-fixture.mp4'
ffmpeg -f lavfi -i 'testsrc2=size=640x360:rate=30' -t 15 -c:v libx264 -b:v 2M -pix_fmt yuv420p -movflags +faststart $env:HERBERGER_VIDEO_FILE
k6 run src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/media-range.js
Remove-Item $env:HERBERGER_VIDEO_FILE
```

Optional: `VUS` (default 5), `DURATION` (default `2m`), and `HERBERGER_INSECURE_TLS=true` for a
self-signed test certificate. k6 exits non-zero when a threshold or setup fails.

To verify the combined memory budget, run `bash src/platform/actions/test/performance.sh` with
the locally built `herberger-platform:ci` image. This runs all three scenarios, checks the
overlap evidence and enforces the 1 GiB cgroup v2 peak memory budget with no OOMs or restarts
(research R16). These are planning baselines for the tested stamp, not support claims.
