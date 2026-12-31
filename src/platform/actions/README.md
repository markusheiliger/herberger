# Platform CI actions

These composite actions own the Platform's toolchain, build, checks, packaging and deployment.
Each can be called separately from the root of a checked-out repository (for example,
`uses: ./src/platform/actions/build`) once its documented prerequisites are available.
The Build workflow calls `prepare`, `build`, `test` and, when needed, `package`. The Deploy
workflow calls `deploy` for each selected stamp. Pipelines select blocks and supply inputs;
they do not define Platform-specific setup, build or test steps.

Back to the [Platform README](../README.md).

| Folder | Step |
|---|---|
| [prepare](prepare/README.md) | Install toolchains and dependencies |
| [build](build/README.md) | Check and build |
| [test](test/README.md) | Run the tests |
| [package](package/README.md) | Hand the tested image to the Deploy workflow |
| [deploy](deploy/README.md) | Deploy the image to an Azure stamp |

For local validation, run the root commands in [prepare](prepare/README.md),
[build](build/README.md) and [test](test/README.md), in that order. They cover the automated
Platform quickstart checks. The Compose k6 run in quickstart §6 is wired into `test` by T127,
once the stamp performance scenarios are in place.

**Does not belong here**: the Platform's code or tests, and deployment definitions.
