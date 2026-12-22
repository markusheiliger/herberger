# Performance checks

[k6](https://k6.io/) scripts for the Platform's planning budgets (research R16). They run
against a running Compose stamp, not against the test suite's in-process host, and are not part
of `dotnet test`.

| Script | Budget |
|--------|--------|
| `management-ui.js` | 95% of Management Web UI actions complete within 1 s (SC-006) |
| `media-range.js` | 95% of video range reads return their first byte within 500 ms (SC-005) |

## Run

Prepare the stamp with an administrator, a coach of a team and an accepted video of that team.
Then, from the repository root:

```powershell
$env:HERBERGER_URL = 'https://club.example'
$env:HERBERGER_ADMIN_EMAIL = '<administrator email>'
$env:HERBERGER_ADMIN_PASSWORD = '<administrator password>'
k6 run src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/management-ui.js

$env:HERBERGER_COACH_EMAIL = '<coach email>'
$env:HERBERGER_COACH_PASSWORD = '<coach password>'
$env:HERBERGER_VIDEO_ID = '<accepted video id>'
k6 run src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/media-range.js
```

Optional: `VUS` (default 5), `DURATION` (default `2m`), and `HERBERGER_INSECURE_TLS=true` for a
self-signed development certificate. k6 exits non-zero when a budget's threshold fails.

While they run, watch the Platform container's memory with `docker stats`; it should stay under
1 GiB (research R16). Record the results in the pull request. These are planning baselines for
the tested stamp, not support claims.
