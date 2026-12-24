# Test Platform

Run `uses: ./src/platform/actions/test` from the repository root with Docker running,
[prepare](../prepare/README.md) dependencies installed and [build](../build/README.md) outputs
available. The action stops on the first failure.

To run the same suites locally from the repository root:

```sh
dotnet test --project src/platform/tests/unit/Herberger.Platform.UnitTests --no-build &&
dotnet test --project src/platform/tests/integration/Herberger.Platform.IntegrationTests --no-build &&
dotnet test --project src/platform/tests/contract/Herberger.Platform.ContractTests --no-build &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e &&
bash src/platform/actions/test/performance.sh
```

The integration suite covers local orchestration, restart recovery and the Compose smoke test.
Playwright covers browser behavior, accessibility and UI timings. The Linux performance step uses
the `herberger-platform:ci` image from Build Platform, Docker Compose with cgroup v2, FFmpeg, k6,
OpenSSL and jq. It starts an isolated stamp with generated secrets, waits for `/health/ready` and
activates its first administrator via an invitation captured by a disposable Mailpit relay.
It runs both k6 scripts and samples the Platform container's cgroup memory (including file cache)
once per second. Any failed threshold or a sample over 1 GiB fails the step. The temporary stamp,
its volumes and the generated files are removed even on failure. See
[quickstart §6](../../../../specs/20261221-210832-herberger-platform/quickstart.md#6-performance-check-principle-ix).

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
