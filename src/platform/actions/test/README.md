# Test Platform

From a repository-root checkout, call `uses: ./src/platform/actions/test` with no inputs.
It requires the runtimes and Chromium from [prepare](../prepare/README.md), the compiled
solution and Management Web UI from [build](../build/README.md), and a running Docker engine.
The integration suite includes local orchestration, restart recovery and Compose stamp smoke
checks. The action stops on the first failed suite.

Run the same suites locally from the repository root:

```bash
dotnet test --project src/platform/tests/unit/Herberger.Platform.UnitTests --no-build
dotnet test --project src/platform/tests/integration/Herberger.Platform.IntegrationTests --no-build
dotnet test --project src/platform/tests/contract/Herberger.Platform.ContractTests --no-build
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e
bash src/platform/actions/test/performance.sh
```

The performance step starts a disposable Compose stamp using `herberger-platform:ci`, generated
secrets and an isolated Mailpit relay for the bootstrap invitation. It waits for `/health/ready`,
runs both [k6 checks](../../tests/integration/Herberger.Platform.IntegrationTests/performance/README.md)
and samples the Platform's cgroup v2 peak memory. A failed k6 threshold, memory above 1 GiB,
an OOM event or a Platform restart fails the step. The stamp, its volumes and generated files
are removed on exit, including on failure. Run on Linux with Docker (cgroup v2), k6, FFmpeg,
OpenSSL, curl and jq.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
