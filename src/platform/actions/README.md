# Platform CI actions

Each composite action can be called independently from a checkout at the repository root.
Use `uses: ./src/platform/actions/<step>` after checkout and supply the prerequisites and inputs
described on the step's page. A pipeline selects and orders these actions; it does not duplicate
the Platform's toolchain, build, or test commands.

`prepare`, `build` and `test` are the entry points for the automated checks in
[Platform quickstart §§1–6](../../../specs/20261221-210832-herberger-platform/quickstart.md).
The Compose stamp performance run in §6 is wired into `test` by T123; until then, run those
k6 checks as documented in the quickstart.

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
