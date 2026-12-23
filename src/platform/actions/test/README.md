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
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e
```

The integration suite covers local orchestration, restart recovery and the Compose smoke test.
Playwright covers browser behavior, accessibility and UI timings. Until T123 wires k6 into the
action, run those budgets using [quickstart §6](../../../../specs/20261221-210832-herberger-platform/quickstart.md#6-performance-check-principle-ix).

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
