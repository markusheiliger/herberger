# Test Platform

Call `./src/platform/actions/test` after checkout with the outputs of [build](../build/README.md)
available (including the local `herberger-platform:ci` image), Docker running and Playwright
Chromium installed by [prepare](../prepare/README.md). The suites stop at the first failure.
xUnit runs independent collections in parallel; tests in each fixture-sharing collection run
serially. The integration suite fails if it does not finish within 30 minutes.

Run the same commands from the repository root on Linux:

```bash
set -e
dotnet test --project src/platform/tests/unit/Herberger.Platform.UnitTests --no-build
timeout --verbose --kill-after=30s 30m dotnet test --project src/platform/tests/integration/Herberger.Platform.IntegrationTests --no-build
dotnet test --project src/platform/tests/contract/Herberger.Platform.ContractTests --no-build
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e
python3 src/platform/actions/test/performance.py
```

The integration suite includes local Aspire orchestration, restart recovery and Compose stamp
smoke checks. The Playwright suite includes axe and UI timing checks. Follow the
[AppHost certificate setup](../../src/Herberger.Platform.AppHost/README.md#development-prerequisites)
before running integration tests.

The Compose performance step needs Linux with Docker Compose and cgroup v2, FFmpeg, k6,
OpenSSL, Python 3, and permission to use `nsenter` and `tc` in the disposable Toxiproxy
container's network namespace (root or passwordless `sudo`). It uses the Chromium installed
by Prepare, or `K6_BROWSER_EXECUTABLE_PATH` if set. The step provisions isolated loopback
ports, test secrets and a local SMTP sink. It gates Management reads, range reads and
browser playback and seeks under the two R16 network profiles, and enforces the Platform's
1 GiB cgroup peak with two live media workers and ten distinct authenticated Staff Managers.
An OOM or restart fails the step. The stamp and volumes are removed even on failure.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
