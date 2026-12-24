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
Playwright covers browser behavior, accessibility and UI timings.

To run just the Compose performance step, run `bash src/platform/actions/test/performance.sh`
from the repository root. On Linux, it requires the local `herberger-platform:ci` image from
[Build Platform](../build/README.md), Docker Compose with cgroup v2, Node.js LTS, k6, FFmpeg with
`libx264`, curl, OpenSSL and jq. The script starts an isolated stamp with generated secrets,
waits for `/health/ready` and activates its first administrator through Mailpit.

k6 uploads and waits for an accepted video, then checks authenticated range reads for a
500 ms first-byte budget. The Node.js/FFmpeg probe uses that same video to require a decoded
frame within 2 seconds both at playback start and after seeking to 7 seconds. The step also
runs the k6 Management API checks and samples the Platform container's cgroup memory (including
file cache) once per second. A failed check or a memory sample over 1 GiB fails the step.
The temporary stamp, its volumes and generated files are removed even on failure. See
[quickstart §6](../../../../specs/20261221-210832-herberger-platform/quickstart.md#6-performance-check-principle-ix).

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the tests themselves, which live in [`platform/tests`](../../tests/README.md).
