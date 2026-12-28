# Platform deployment

How the Platform is deployed. A stamp serves exactly one club.

Back to the [Platform README](../README.md).

| Folder | Contents |
|---|---|
| [workload](workload/README.md) | Start a club stamp from a clean machine, configure secrets, and verify `/health/ready` |
| [infrastructure](infrastructure/README.md) | The Azure resources a stamp runs on, as a Bicep deployment at subscription scope |

The Deploy workflow (`.github/workflows/deploy.yml`) deploys stamps to Azure through the
Platform's [deploy action](../actions/deploy/README.md).

No host operating system, CPU architecture, or GPU is claimed as supported.

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../src/Herberger.Platform.AppHost/README.md), or CI steps, which belong
in [actions](../actions/README.md).
