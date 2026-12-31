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
```

The integration suite includes local Aspire orchestration, restart recovery and Compose stamp
smoke checks. The Playwright suite includes axe and UI timing checks. T127 adds the separate
Compose k6 performance run.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
