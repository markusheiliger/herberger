# Platform deployment

Deploy one Platform stamp per club. Start with the [operator runbook](workload/README.md#from-a-clean-host-to-ready)
to configure Compose, mount secret files, and verify `/health/ready` over HTTPS.

Back to the [Platform README](../README.md).

| Folder | Contents |
|---|---|
| [workload](workload/README.md) | Four-service Docker Compose stamp, optional HTTPS and SMTP overrides, operator settings, and secrets |
| [infrastructure](infrastructure/README.md) | The Azure resources a stamp runs on, as a Bicep deployment at subscription scope |

The Deploy workflow (`.github/workflows/deploy.yml`) deploys stamps to Azure through the
Platform's [deploy action](../actions/deploy/README.md). No host operating system, CPU
architecture, or GPU configuration is claimed as supported.

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../src/Herberger.Platform.AppHost/README.md), or CI steps, which belong
in [actions](../actions/README.md).
