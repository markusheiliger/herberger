# Platform CI actions

Each composite action can be called independently from a checkout at the repository root.
On a fresh GitHub-hosted Ubuntu runner, checkout and invoke only the desired entry point:

```yaml
steps:
  - uses: actions/checkout@v4
  - uses: ./src/platform/actions/test
```

Replace `test` with `build` to build without running tests, or `prepare` to install dependencies
only. Test calls build; build calls prepare. When a pipeline invokes all three, successful
preparation and local build are reused within that job. Use one checkout per job.

`prepare`, `build` and `test` are the entry points for the automated checks in
[Platform quickstart §§1–6](../../../specs/20261221-210832-herberger-platform/quickstart.md),
including the Compose stamp performance run in §6. The contract suite checks the action entry
points for unconditional prerequisite steps so they do not require earlier pipeline steps.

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
