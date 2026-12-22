# Staff CI actions

The composite actions that set up, build and test the Staff in CI.
`.github/workflows/build-and-test.yml` runs them in this order in its `staff` job, and the
implementation agent runs `prepare` before it works on the code.

Until the Staff has code, each action only prints a notice; the spec that adds the code replaces its steps.

Back to the [Staff README](../README.md).

| Folder | Step |
|---|---|
| [prepare](prepare/README.md) | Install toolchains and dependencies |
| [build](build/README.md) | Check and build |
| [test](test/README.md) | Run the tests |

Changing how the Staff is built or tested means changing these actions, not the workflow.

**Does not belong here**: the Staff's code or tests, and deployment definitions.
