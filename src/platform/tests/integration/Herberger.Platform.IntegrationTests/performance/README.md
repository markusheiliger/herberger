# Platform performance checks

Run these k6 checks against a disposable Compose stamp with a built Management UI and an
active administrator. The scripts create test data using the Management and Client APIs:
the administrator is assigned to a new team as its coach, and the media scripts upload and
wait for their own accepted H.264 video before measuring. Don't use a production stamp.

| Script | Failing threshold |
| --- | --- |
| `management-ui.js` | 95% of authenticated Management HTTP reads finish within 1 s |
| `media-range.js` | Every authenticated byte-range read returns its first byte within 500 ms |
| `media-playback.js` | First decoded frame for playback and for each of three seeks within 2 s |

From the repository root, point k6 at the test stamp and supply the administrator credentials
in the environment. Use Chromium with H.264 support (the Prepare action installs Playwright
Chromium); set `K6_BROWSER_EXECUTABLE_PATH` if k6 cannot find it. A sample run:

```bash
export HERBERGER_URL=https://localhost:8443
export HERBERGER_ADMIN_EMAIL=admin@example.org
# Set HERBERGER_ADMIN_PASSWORD in the environment without logging it.
export HERBERGER_VIDEO_FILE=/tmp/herberger-playback.mp4
ffmpeg -f lavfi -i testsrc2=size=640x360:rate=30 -t 12 -c:v libx264 \
  -pix_fmt yuv420p -movflags +faststart "$HERBERGER_VIDEO_FILE"
scripts=src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance
k6 run "$scripts/management-ui.js"
k6 run "$scripts/media-range.js"
k6 run "$scripts/media-playback.js"
```

Set `HERBERGER_INSECURE_TLS=true` only for a self-signed test stamp. The HTTP scripts
accept `VUS` (default 5) and `DURATION` (default `2m`). k6 exits nonzero when a threshold
fails; setup and fixture generation aren't included in the measurements. To run the full
gate, including the resource check, use the [Test Platform action](../../../../actions/test/README.md).
