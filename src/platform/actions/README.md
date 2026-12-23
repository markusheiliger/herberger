# Platform actions

Invoke each composite action independently from a checked-out repository root using
`uses: ./src/platform/actions/<name>`. Each action documents the inputs or artifacts it needs;
none calls a pipeline. The linked READMEs also give the corresponding local commands for
setup, build and test.

Back to the [Platform README](../README.md).

| Folder | Step |
|---|---|
| [prepare](prepare/README.md) | Install toolchains and dependencies |
| [build](build/README.md) | Check and build |
| [test](test/README.md) | Run the tests |
| [package](package/README.md) | Hand the tested image to the Deploy workflow |
| [deploy](deploy/README.md) | Deploy the image to an Azure stamp |

Together, `prepare`, `build` and `test` own the automated checks in the
[Platform quickstart, sections 1–6](../../../specs/20261221-210832-herberger-platform/quickstart.md):
format and build, the .NET and browser suites, and the performance checks. The Compose/k6
performance run is not wired into `test` yet (T123); use the quickstart to run k6 directly.

Pipelines only invoke these actions for Platform setup, build and test. Keep Platform-specific
toolchain, build and test steps in this block, not in pipeline definitions.

**Does not belong here**: the Platform's code or tests, and deployment definitions.
