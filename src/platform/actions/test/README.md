# Test Platform

`action.yml` runs after [build](../build/README.md). Integration and contract tests use
parallel xUnit collections; the integration step fails if the suite crosses 30 minutes.
The suites cover the local AppHost, restart recovery and the Compose stamp. Playwright covers
the Management Web UI, including keyboard, accessibility and interaction timing checks.
The final step uses k6 against a disposable Compose stamp. It gates Management reads, range
time to first byte, and decoded playback and seek latency, then checks peak Platform memory
under concurrent media intake and ten authenticated Staff Managers. It requires Linux Docker
with cgroup v2, OpenSSL, and the toolchains installed by Prepare. The stamp and its volumes
are removed even if a check fails.

With Docker running and the build outputs available, follow the
[AppHost HTTPS prerequisites](../../src/Herberger.Platform.AppHost/README.md#development-prerequisites)
to trust the development certificate. Then run the suites from the repository root on Linux.
Stop on the first failure:

```bash
dotnet test --project src/platform/tests/unit/Herberger.Platform.UnitTests --no-build &&
timeout --kill-after=10s 30m dotnet test --project src/platform/tests/integration/Herberger.Platform.IntegrationTests --no-build &&
dotnet test --project src/platform/tests/contract/Herberger.Platform.ContractTests --no-build &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e &&
python3 src/platform/actions/test/performance.py
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
