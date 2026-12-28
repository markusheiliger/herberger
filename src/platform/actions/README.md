# Platform CI actions

The Platform owns its toolchain setup, builds, checks and tests. Pipelines invoke these
composite actions rather than defining Platform-specific steps. Each action also documents
what to run from the repository root without a pipeline, after its prerequisites are in place.
Run `prepare`, `build` and `test` in order to run the automated quickstart checks, including
the disposable Compose performance and resource gates.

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
