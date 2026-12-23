# Platform CI actions

The composite actions that set up, build, test and deploy the Platform in CI.
`.github/workflows/build-and-test.yml` runs `prepare`, `build`, `test` and `package` in this order
in its `platform` job, and the implementation agent runs `prepare` before it works on the code.
`.github/workflows/deploy.yml` runs `deploy` in its `platform` job.

Back to the [Platform README](../README.md).

| Folder | Step |
|---|---|
| [prepare](prepare/README.md) | Install toolchains and dependencies |
| [build](build/README.md) | Check and build |
| [test](test/README.md) | Run the tests |
| [package](package/README.md) | Hand the tested image to the Deploy workflow |
| [deploy](deploy/README.md) | Deploy the image to an Azure stamp |

Changing how the Platform is built, tested or deployed means changing these actions, not the
workflows.

**Does not belong here**: the Platform's code or tests, and deployment definitions.
