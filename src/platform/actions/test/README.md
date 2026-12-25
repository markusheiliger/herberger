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
```

T123 adds the automated Compose stamp performance check. Until then, run the k6 checks
against a running test stamp as described in the [performance guide](../../tests/integration/Herberger.Platform.IntegrationTests/performance/README.md).

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
