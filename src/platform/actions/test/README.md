# Test Platform

From a repository-root checkout on a GitHub-hosted Ubuntu runner with Docker, call
`uses: ./src/platform/actions/test` with no inputs. It invokes [build](../build/README.md)
without publishing, so it can run without earlier actions or registry credentials.
The integration suite includes local orchestration, restart recovery and Compose stamp smoke
checks. The action provisions the runner's user-scoped HTTPS development certificate for the
Aspire smoke test and stops on the first failed suite.

Before running the same suites locally, set up HTTPS using the
[AppHost prerequisites](../../src/Herberger.Platform.AppHost/README.md#development-prerequisites).
Run the suites from the repository root:

```bash
dotnet test --project src/platform/tests/unit/Herberger.Platform.UnitTests --no-build
dotnet test --project src/platform/tests/integration/Herberger.Platform.IntegrationTests --no-build
dotnet test --project src/platform/tests/contract/Herberger.Platform.ContractTests --no-build
npm --prefix src/platform/src/Herberger.Platform.ManagementUi test
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run e2e
bash src/platform/actions/test/performance.sh
```

The Playwright test setup starts and seeds a disposable Platform. If you supply an external
`HERBERGER_E2E_BASE_URL`, it must point to a disposable stamp with the same test accounts
and timing fixtures as [`e2e/global-setup.ts`](../../src/Herberger.Platform.ManagementUi/e2e/global-setup.ts):
four matching video and artifact pairs and four failed deliveries. The timing tests delete
the media and retry those deliveries. Supply the full rendered invitation and recovery URLs as
`invitation` and `recovery` in each `HERBERGER_E2E_ACCOUNT_TIMING_LINKS` entry (alongside `email`),
and the rendered job-failure URL in `HERBERGER_E2E_FAILED_ANALYSIS_LINK`.

The performance step starts a disposable Compose stamp using `herberger-platform:ci`, generated
secrets and an isolated Mailpit relay for the bootstrap invitation. It waits for `/health/ready`,
runs the [k6 checks](../../tests/integration/Herberger.Platform.IntegrationTests/performance/README.md)
and samples the Platform's cgroup v2 peak memory. A failed latency threshold, missing overlap
between two media processes and ten authenticated Staff Managers, memory above 1 GiB, an OOM
event or a Platform restart fails the step. The stamp, its volumes and generated files
are removed on exit, including on failure. Run on Linux with Docker (cgroup v2), k6, FFmpeg,
OpenSSL, curl and jq.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
