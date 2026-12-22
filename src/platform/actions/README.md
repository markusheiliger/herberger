# Platform CI actions

The composite actions that set up, build and test the Platform in CI.
`.github/workflows/build-and-test.yml` runs them in this order in its `platform` job, and the
implementation agent runs `prepare` before it works on the code.

Back to the [Platform README](../README.md).

| Folder | Step |
|---|---|
| [prepare](prepare/README.md) | Install toolchains and dependencies |
| [build](build/README.md) | Check and build |
| [test](test/README.md) | Run the tests |

Changing how the Platform is built or tested means changing these actions, not the workflow.

**Does not belong here**: the Platform's code or tests, and deployment definitions.
