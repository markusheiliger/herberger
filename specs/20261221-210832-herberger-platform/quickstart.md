# Quickstart: Validating the Herberger Platform

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md)

This guide shows how to prove that the Platform meets the spec once it is implemented. It
lists commands and expected outcomes; contracts and data rules are linked, not repeated. The
commands assume a Windows or Linux development machine with Docker running. These are
development prerequisites, not support claims (Principle IV).

## Prerequisites

- .NET 10 SDK, Node.js LTS with npm, and Docker (Docker Desktop on Windows and macOS).
- FFmpeg with `ffprobe` on `PATH`, needed by the media integration tests.
- k6 and Playwright Chromium, needed for the performance check (§6).
- Run every command from the repository root.

## 1. Quality gates (Principle VI)

```powershell
dotnet format src/platform --verify-no-changes
dotnet build src/platform -warnaserror
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run lint
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run typecheck
```

**Expected**: no formatting changes, no warnings, and no lint or type errors.

## 2. Automated suites (Principle VII)

```powershell
dotnet test src/platform/tests/unit
dotnet test src/platform/tests/integration   # Testcontainers: PostgreSQL + RustFS
dotnet test src/platform/tests/contract      # drift + shape checks against src/shared/platform-api and the Management API document
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e   # Playwright + axe
```

**Expected**: all suites pass. The scenarios below name the tests that must exist and pass.

| Scenario | Proves | Where |
|---|---|---|
| A fresh database is migrated; running `initialize` twice leaves the second run without changes | FR-035, FR-036 | integration |
| A failing migration, a missing secret, or an old schema version keeps `/health/ready` at `503` and returns `503 not-ready` for API calls | User Story 1, scenarios 2, 3 and 5; SC-001 | integration |
| Management API responses validate against `management.v1.openapi.yaml` | FR-041, SC-009 | integration |
| Revoking the last administrator returns `409 last-administrator` | FR-012 | unit + integration |
| An administrator not assigned to the team on Client endpoints, a coach on another team's match, a revoked coach, and an anonymous caller are each denied and recorded as Access Denials | FR-042, SC-003 | contract |
| Interrupting an upload, resending a part and then completing it gives exactly one `pending` video | FR-019 | integration |
| An unsupported codec is `rejected` with a reason; H.264 in MKV is `accepted` with a fast-start MP4 rendition | FR-024, FR-025 | integration (FFmpeg test fixtures) |
| A `Range: bytes=1000000-` request returns `206` and streams the data, and Platform memory stays flat for a 2 GiB file | FR-023 | integration |
| 20 concurrent claims on one job give exactly one `201` | SC-010 | contract |
| A job credential is rejected for another job's input, for Manager endpoints and after its outcome | User Story 5, scenarios 5 and 6 | contract |
| With the fake clock advanced 5 minutes without progress, the attempt expires, the job is available again, and the third expiry marks the job failed and queues one administrator email | FR-030, FR-038a | integration |
| A duplicate outcome report creates no second artifact or workflow step | FR-031 | contract |
| A completed analysis emails only the requesting coach; a coach who turned notification emails off receives nothing | FR-038a, FR-038b | integration (SMTP test server) |
| When the relay is down, the triggering action still succeeds, the email ends `failed` after 3 attempts, and an administrator can retry it | Edge cases, FR-011 | integration |
| Revoking a Manager queues the revocation email and makes its open credentials fail | FR-038a, User Story 5, scenario 2 | integration |
| A job reported with `resourceNeedsUnmet` is recorded as a failure | FR-028a | contract |
| Management Web UI tasks are completed by keyboard only, with axe reporting no violations | SC-007 | e2e |

## 3. Local orchestration (User Story 7)

```powershell
dotnet run --project src/platform/src/Herberger.Platform.AppHost
```

**Expected**:
- The Aspire dashboard shows PostgreSQL, RustFS, `initialize` (completed), the Platform and
  the Vite development server.
- `GET https://localhost:<port>/health/ready` returns `ready`.
- No Staff or Client resource is listed (FR-040).

## 4. Restart recovery (User Story 6)

1. With local orchestration running, start three analyses. Let a test Staff Manager claim one
   job, use the [Staff API](contracts/staff-api.md) to complete a second, and leave the third
   waiting.
2. Restart the Platform resource from the Aspire dashboard.
3. Within 60 seconds of readiness, every analysis shows the same stage as before. The claimed
   job accepts its outcome, and the waiting job can still be claimed (SC-004).

The integration suite automates the same check
(`WorkflowRecoveryTests` restarts the Platform host against the same database).

## 5. Compose stamp smoke test (User Story 1)

*Deferred* until an environment exists that can create, deploy and remove a temporary stamp
(SC-002).

Set up `operator.env` and the secret files as described in the
[workload instructions](../../src/platform/deploy/workload/README.md), then run from the
repository root:

```powershell
$stamp = 'src/platform/deploy/workload'
docker compose --env-file "$stamp/operator.env" -f "$stamp/compose.yaml" up -d
docker compose --env-file "$stamp/operator.env" -f "$stamp/compose.yaml" ps --all
```

**Expected**:
- `init` exits with `0` before `platform` starts, and `platform` becomes healthy.
- `postgres` and `rustfs` publish no host ports.
- Removing `smtp_password` from the secrets makes the next start fail with a message naming
  the secret ([operations contract](contracts/operations.md)).

## 6. Performance check (Principle IX)

Follow the [performance harness instructions](../../src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/README.md)
on the local network of a disposable test stamp. Run both the browser and k6 checks:

| Check | Expected |
|---|---|
| Browser: create and archive teams (20 samples per action) | Visible acknowledgement in at most 100 ms for every sample; visible final success in at most 1 s for at least 95% of samples per action (FR-016, SC-006) |
| Browser: start an accepted video and seek to a later position (20 samples each) | Playback starts and presents a frame, and seek completes and presents a frame near the requested position, each in at most 2 s for every sample (SC-005) |
| k6: authenticated media range reads | First-byte waiting time at p95 below 500 ms, reported separately from browser playback and seek (R16) |
| k6: Management HTTP reads | p95 response duration below 1 s; this is a server-side baseline, not a measure of visible UI feedback |
| Playwright: Compose container memory during video intake and range reads | Kernel-reported peak at most 1 GiB, including native FFmpeg and ffprobe, with no hard-limit pressure, OOM or restart (R16) |

Record browser p95/max per action, k6 p95s, peak memory, fixture, runner and stamp configuration
in the pull request. The browser playback harness exercises the Platform endpoint with Chromium's
video element; it is not a qualification of the desktop Client or of a deployment combination.
