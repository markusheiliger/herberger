# Platform deployment

A stamp serves exactly one club. To bring a fresh stamp online, start with the
[operator walkthrough](workload/README.md#deploy-a-stamp). It takes you from the
Docker prerequisites through runtime secrets to `GET /health/ready` returning `ready`.
No host operating system, CPU architecture or GPU is claimed as supported.

Back to the [Platform README](../README.md).

| Folder | Contents |
|---|---|
| [workload](workload/README.md) | The Docker Compose stamp, its operator settings and secrets, and the script that installs it on an Azure VM |
| [infrastructure](infrastructure/README.md) | The Azure resources a stamp runs on, as a Bicep deployment at subscription scope |

The Deploy workflow (`.github/workflows/deploy.yml`) deploys stamps to Azure through the
Platform's [deploy action](../actions/deploy/README.md).

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../src/Herberger.Platform.AppHost/README.md), or CI steps, which belong
in [actions](../actions/README.md).
