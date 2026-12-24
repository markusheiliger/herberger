# Platform deployment

A stamp serves exactly one club. On a clean machine, install Docker Engine with Docker Compose
v2 (2.24.4 or newer for the proxy overrides), then obtain this repository and follow the
[stamp deployment steps](workload/README.md#deploy-a-stamp) through the `/health/ready` check.
Before starting, choose the public HTTPS name and certificate or proxy, configure an SMTP relay,
and decide who receives the first administrator invitation.

The workload uses Linux container images. No host operating system, CPU architecture or GPU
configuration is claimed as supported.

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
