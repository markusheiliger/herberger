# Performance checks

[k6](https://k6.io/) scripts for the Platform's planning budgets (research R16). They run
against a running Compose stamp, not against the test suite's in-process host, and are not part
of `dotnet test`.

| Script | Budget |
|--------|--------|
| `management-ui.js` | 95% of authenticated Management HTTP reads complete within 1 s (research R16); Playwright measures UI action timing separately |
| `media-range.js` | Every authenticated playback range read returns its first byte within 500 ms (SC-005) |

## Run

Start a disposable [Compose stamp](../../../../deploy/workload/README.md) and activate its first
administrator with the invitation email. The media script uses Management to create a team and
assign the administrator as its coach, then uses the Client API to create a match, upload a video,
and wait for inspection. No database or object store access is needed. Run the media script first
so the Management read test sees the seeded data.

From the repository root (Bash, with FFmpeg and k6 installed):

```bash
export HERBERGER_URL=https://localhost:8443
export HERBERGER_ADMIN_EMAIL='<administrator email>'
read -rsp 'Test administrator password: ' HERBERGER_ADMIN_PASSWORD; echo
export HERBERGER_ADMIN_PASSWORD
export HERBERGER_VIDEO_FILE="$(mktemp --suffix=.mp4)"
ffmpeg -v error -y -f lavfi -i testsrc2=size=640x360:rate=25 -t 10 \
  -c:v libx264 -pix_fmt yuv420p -movflags +faststart "$HERBERGER_VIDEO_FILE"

performance=src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance
k6 run "$performance/media-range.js"
k6 run "$performance/management-ui.js"
rm -- "$HERBERGER_VIDEO_FILE"
unset HERBERGER_ADMIN_PASSWORD
```

Optional: `VUS` (default 5), `DURATION` (default `2m`), and `HERBERGER_INSECURE_TLS=true` for a
self-signed test certificate. Setup errors, incorrect responses and threshold misses fail the
run. The video fixture must be an MP4 accepted by the Platform's media limits.

While they run, watch the Platform container's memory with `docker stats`; it should stay under
1 GiB (research R16). Record the results in the pull request. These are planning baselines for
the tested stamp, not support claims.
