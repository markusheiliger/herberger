# Client CI actions

The composite actions that set up, build and test the Client in CI.
`.github/workflows/build-and-test.yml` runs them in this order in its `client` job, and the
implementation agent runs `prepare` before it works on the code.

Until the Client has code, each action only prints a notice; the spec that adds the code replaces its steps.

Back to the [Client README](../README.md).

| Folder | Step |
|---|---|
| [prepare](prepare/README.md) | Install toolchains and dependencies |
| [build](build/README.md) | Check and build |
| [test](test/README.md) | Run the tests |

Changing how the Client is built or tested means changing these actions, not the workflow.

**Does not belong here**: the Client's code or tests, and deployment definitions.
