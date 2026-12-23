# Platform deployment

How the Platform is deployed. A stamp serves exactly one club.

Back to the [Platform README](../README.md).

| Folder | Contents |
|---|---|
| [workload](workload/README.md) | The canonical [Compose file](workload/compose.yaml), operator instructions, settings and secrets, and the script that installs the stamp on an Azure VM |
| [infrastructure](infrastructure/README.md) | The Azure resources a stamp runs on, as a Bicep deployment at subscription scope |

The Deploy workflow (`.github/workflows/deploy.yml`) deploys stamps to Azure through the
Platform's [deploy action](../actions/deploy/README.md).

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../src/Herberger.Platform.AppHost/README.md), or CI steps, which belong
in [actions](../actions/README.md).
