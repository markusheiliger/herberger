# Quickstart: Validating the Herberger Platform

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md)

This guide shows how to prove that the Platform meets the spec once it is implemented. It
lists commands and expected outcomes; contracts and data rules are linked, not repeated. The
commands assume a Windows or Linux development machine with Docker running. These are
development prerequisites, not support claims (Principle IV).

## Prerequisites

- .NET 10 SDK, Node.js LTS with npm, and Docker (Docker Desktop on Windows and macOS).
- FFmpeg with `ffprobe` on `PATH`, needed by the media integration tests.
- k6, needed only to run the performance check (§6) by hand.
- Run every command from the repository root.

## 1. Quality gates (Principle VI)

1. Follow [Prepare Platform](../../src/platform/actions/prepare/README.md) from the repository
   root to restore the .NET and npm packages and install Playwright Chromium and its dependencies.
2. Follow [Build Platform](../../src/platform/actions/build/README.md) to run the quality gates
   and build the .NET solution, the Management UI and the local `herberger-platform:ci` image.

**Expected**: no formatting changes, no warnings, and no lint or type errors.

## 2. Automated suites (Principle VII)

After §1, follow the [AppHost HTTPS prerequisites](../../src/platform/src/Herberger.Platform.AppHost/README.md#development-prerequisites)
to trust the development certificate for the Aspire smoke test. On Linux, keep `SSL_CERT_DIR`
set in the shell that runs the integration suite. Then run the suites below as described in
[Test Platform](../../src/platform/actions/test/README.md). Compose smoke tests use the local
`herberger-platform:ci` image; Playwright's default setup uses the built API and UI.

```powershell
dotnet test --project src/platform/tests/unit/Herberger.Platform.UnitTests --no-build
dotnet test --project src/platform/tests/integration/Herberger.Platform.IntegrationTests --no-build
dotnet test --project src/platform/tests/contract/Herberger.Platform.ContractTests --no-build
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e   # Playwright + axe
```

**Expected**: all suites pass. The scenarios below name the tests that must exist and pass.

| Scenario | Proves | Where |
|---|---|---|
| A fresh database is migrated; running `initialize` twice leaves the second run without changes | FR-035, FR-036 | integration |
| A missing or unreadable required runtime secret makes `initialize` or Platform startup exit nonzero. The diagnostic names the secret without exposing its value, and no ready listener is available. | User Story 1, scenario 3; FR-043 | `SecretsTests.cs` |
| With the Platform listener running, incomplete or failed initialization (including a failed migration or an older schema) makes `/health/ready` return HTTP `503` and API calls return `503 not-ready`. | User Story 1, scenarios 2 and 5; SC-001 | `ReadinessTests.cs`, `ComposeStampSmokeTests.cs` |
| Management API responses validate against `management.v1.openapi.yaml` | FR-041, SC-009 | integration |
| Revoking the last administrator returns `409 last-administrator` | FR-012 | unit + integration |
| An administrator not assigned to the team on Client endpoints, a coach on another team's match, a revoked coach, and an anonymous caller are each denied and recorded as Access Denials | FR-042, SC-003 | contract |
| Interrupting an upload, resending a part and then completing it gives exactly one `pending` video | FR-019 | integration |
| An unsupported codec is `rejected` with a reason; H.264 in MKV is `accepted` with a fast-start MP4 rendition | FR-024, FR-025 | integration (FFmpeg test fixtures) |
| A `Range: bytes=1000000-` request returns `206` and streams the data, and Platform memory stays flat for a 2 GiB file | FR-023 | integration |
| 20 concurrent claims on one job give exactly one `201` | SC-010 | contract |
| A job credential is rejected for another job's input, for Manager endpoints and after its outcome | User Story 5, scenarios 5 and 6 | contract |
| With the fake clock advanced 5 minutes without progress, the attempt expires and the job is available again. The third expiry marks the job failed and captures eligible opted-in administrators in the terminal transaction. Later transactions queue one outbox row per captured recipient in bounded pages and checkpoint each page atomically, including across restart | FR-030, FR-038a, FR-038b | integration |
| A duplicate outcome report creates no second artifact or workflow step | FR-031 | contract |
| A completed analysis emails only the requesting coach; a coach who turned notification emails off receives nothing | FR-038a, FR-038b | integration (SMTP test server) |
| When the relay is down, the triggering action still succeeds, the email ends `failed` after 3 attempts in total, and an administrator can retry it | Edge cases, FR-011 | integration |
| When the relay connection drops after the message was handed over, or the Platform stops while sending, the email ends `failed` as "delivery uncertain" and is not resent automatically | FR-038a, research R17 | integration (SMTP test server) |
| A job credential replays its stored outcome after the analysis was withdrawn; every other call with it gets `401` | User Story 5, scenario 6 | contract |
| Revoking a Manager queues the revocation email and makes its open credentials fail | FR-038a, User Story 5, scenario 2 | integration |
| A job reported with `resourceNeedsUnmet` is recorded as a failure | FR-028a | contract |
| A failed attempt's job log and history are readable by an administrator, with its trace ID; repeated progress reports appear as one entry with their count and last percentage; repeated rejected calls of one error type, from the job or the Manager holding the claim, appear as one entry with their count; a rejected call from another Manager appears only in the access-denial audit; a coach and the job credential are denied | FR-033, research R19 | contract |
| Management Web UI tasks are completed by keyboard only, with axe reporting no violations | SC-007 | e2e |

The keyboard-only walkthrough runs in the default suite with deterministic fixtures (research
R18). The assistive-technology review in §7.2, a release acceptance check, does not replace it.

## 3. Local orchestration (User Story 7)

The integration suite automates this check (`AppHostSmokeTests` starts the AppHost with
Aspire's testing host). To run it by hand:

```powershell
dotnet run --project src/platform/src/Herberger.Platform.AppHost
```

**Expected**:
- The Aspire dashboard shows PostgreSQL, RustFS, `initialize` (completed), the Platform and
  the Vite development server.
- `GET https://localhost:<port>/health/ready` returns `ready`.
- No Staff or Client resource is listed (FR-040).

## 4. Restart recovery (User Story 6)

The integration suite automates this check (`WorkflowRecoveryTests` restarts the Platform host
against the same database). To run it by hand:

1. With local orchestration running, start three analyses. Let a test Staff Manager claim one
   job, use the [Staff API](contracts/staff-api.md) to complete a second, and leave the third
   waiting.
2. Restart the Platform resource from the Aspire dashboard.
3. Within 60 seconds of readiness, every analysis shows the same stage as before. The claimed
   job accepts its outcome, and the waiting job can still be claimed (SC-004).

## 5. Compose stamp smoke test (User Story 1)

The integration suite automates this check (`ComposeStampSmokeTests` starts the stamp with test
secrets). To run it by hand, prepare `src/platform/deploy/workload/operator.env`, the image,
and the secret files as described in the [workload runbook](../../src/platform/deploy/workload/README.md).
From the repository root, run these commands for direct TLS and authenticated SMTP, as configured
in `operator.env.example`:

```powershell
docker compose --env-file src/platform/deploy/workload/operator.env -f src/platform/deploy/workload/compose.yaml -f src/platform/deploy/workload/compose.smtp-auth.yaml up -d --no-build
docker compose --env-file src/platform/deploy/workload/operator.env -f src/platform/deploy/workload/compose.yaml -f src/platform/deploy/workload/compose.smtp-auth.yaml ps -a
```

Keep the same `--env-file` and ordered `-f` options for startup, status, and logs. For a relay
without authentication, clear `HERBERGER_SMTP_USERNAME` in `operator.env` and omit the SMTP
override and password file. If a proxy terminates TLS, add
`-f src/platform/deploy/workload/compose.reverse-proxy.yaml` or
`-f src/platform/deploy/workload/compose.caddy.yaml` after the base file and before the SMTP
override, if used.

**Expected**:
- `init` logs successful completion of the one-shot process before `platform` becomes healthy,
  including when Docker restarts only `platform`.
- `postgres` and `rustfs` publish no host ports.
- With a nonblank `HERBERGER_SMTP_USERNAME`, removing `secrets/smtp_password` makes the next
  start fail with a message naming the secret (see the [operations contract](contracts/operations.md)).

Whether an operator gets a fresh stamp to ready in under 30 minutes (SC-002) is a release
acceptance check (§7.1).

## 6. Performance check (Principle IX)

`src/platform/actions/test` runs Playwright timings in the `e2e` suite, then runs the k6
checks on a disposable Compose stamp. A missed threshold fails the run. To run the same
Compose check from the repository root after the Build action:

```bash
python src/platform/actions/test/performance.py
```

To run only k6 against an existing test stamp, follow the
[performance guide](../../src/platform/tests/integration/Herberger.Platform.IntegrationTests/performance/README.md).

**Expected**:
- Management actions: visible acknowledgement within 100 ms and 95% complete within 1 second
  (Playwright timings, SC-006).
- Management HTTP reads: 95% complete within 1 second (k6).
- Media range reads: first byte within 500 ms under each reference network profile (k6, SC-005).
- Authenticated media playback and seek: each within 2 s on the local stamp under each reference
  network profile, the wired club LAN and club Wi-Fi of research R16 (k6 browser, SC-005).
- The Platform container stays within 1 GiB with no OOMs or restarts, and the run observes two
  live FFmpeg or ffprobe processes overlapping an authenticated batch from ten distinct Staff
  Managers (research R16).

## 7. Release acceptance checks

These success criteria can only be verified by a person; each check states why no automated
check suffices. They are carried out at the Release level and recorded in the release checklist
(`docs/platform-release-checklist.md`). They never block a merge and never replace the automated
tests above (Principle VII). Research R17 states which automated evidence covers each criterion
before merge.

### 7.1 Operator brings a fresh stamp online (SC-002)

**Why a person**: whether the deployment documentation is enough without help can only be shown
by someone following it unaided; the Compose smoke test (§5) proves the steps work, not that they
are understandable.

1. On a clean machine with Docker, start a timer and follow
   [`src/platform/deploy/README.md`](../../src/platform/deploy/README.md) without other help.
2. Stop the timer when `/health/ready` reports `ready`.
3. Pass when the operator reaches ready in under 30 minutes.

| Date | Checked by | Machine and Docker version | Time to ready | Result |
|---|---|---|---|---|
| | | | | |

### 7.2 Management Web UI accessibility review (SC-007)

**Why a person**: screen-reader operation, meaningful focus order and understandable labels and
error text can only be judged by a person; axe and the keyboard-only tests (§2) cover the rest.

1. Review every Management Web UI page against `docs/ux-conventions.md` and WCAG 2.2 Level AA,
   including what axe cannot check: meaningful focus order, understandable labels and error
   text, and use with a screen reader.
2. Pass when no WCAG 2.2 AA failure remains; record each finding in the release checklist.

| Date | Checked by | Browser and assistive technology | Findings | Result |
|---|---|---|---|---|
| | | | | |

### 7.3 Administrator manages a member without assistance (SC-008)

**Why a person**: only an administrator who has not used the UI before can show that the flow
needs no assistance; the administration e2e tests (§2) prove that it works.

1. Give an administrator who has not used the UI before a running stamp and no instructions.
2. Time them while they invite a member, assign the member to an existing team, and later
   revoke the member's access. Count only active time.
3. Pass when the three steps take under 3 minutes in total without assistance.

| Date | Checked by | Administrator | Combined active time | Result |
|---|---|---|---|---|
| | | | | |

## 8. Release acceptance check on a club's network

**Why a person**: this check depends on a club's own network and playback device, which no
reproducible environment has. It is a release acceptance check, carried out at the Release
level for a club's deployment and recorded in the release checklist
(`docs/platform-release-checklist.md`); it never blocks a merge (research R17). The automated
gate for this feature is the Compose check under both reference network profiles in §6.

### 8.1 Media latency on the club's network (SC-005)

1. On the club's network, sign in to the Client as a coach of a team with an accepted video.
2. Start playback, then seek to three different positions, timing each from the request until
   the picture moves.
3. Pass when playback and every seek start within 2 seconds.

| Date | Club | Network and playback device | Slowest start | Result |
|---|---|---|---|---|
| | | | | |
