# Platform infrastructure

The Azure resources a stamp runs on, as one Bicep deployment at subscription scope. Each stamp
gets its own resource group, `rg-herberger-<name>`: previews (`pr-<number>`) in the TEST
subscription, production stamps (one per club) in PROD. The Platform's
[deploy action](../../actions/deploy/README.md) deploys `main.bicep` with
[azure/bicep-deploy](https://github.com/Azure/bicep-deploy); deploying again updates the stamp.

Back to the [Platform deployment](../README.md).

| File | Purpose |
|---|---|
| `main.bicep` | Subscription scope: the stamp's resource group, tagged `herberger-stamp`, `herberger-kind` and, for previews, `herberger-pr` |
| `stamp.bicep` | The resource group's content: VM, static public IP with its Azure DNS name (`herberger-<name>-<suffix>.<region>.cloudapp.azure.com`), network security group (only HTTPS on port 443 from the internet; no SSH) and the Custom Script extension that installs the [workload](../workload/README.md) on every deployment |
| `cloud-init.yaml` | Installs Docker and Docker Compose when the VM is created |

The extension copies the workload's `compose.yaml` unchanged and adds the Caddy override for
automatic HTTPS on port 443. It writes `operator.env` from the stamp's settings and stages
passwords as key-per-file secrets in a private temporary directory on the VM. `install.sh`
installs the SMTP file, generates the database and storage credentials on the VM, and starts the
stamp. The VM downloads the tested Platform image from the build artifact with the
deploying job's token, which expires with the job. Secrets and the token travel only in the
extension's encrypted protected settings. The deployment needs only Contributor on the
subscription; it creates no role assignments.

The VM image and size selected by the template are deployment settings, not claims of support
for a host operating system, CPU architecture or GPU.

## Limits

- Data lives on the VM's OS disk. Backups are, as for every stamp, the operator's
  responsibility.
- Azure can't change `cloud-init.yaml` on an existing VM; changes only reach new stamps.
- The public host name is the Azure DNS name; custom domains are not configured.
- Azure requires an SSH key for Linux VMs: `stamp.bicep` holds a public key whose private key was
  discarded.

**Does not belong here**: what runs on the VM, which belongs in [workload](../workload/README.md),
or deciding which stamps to deploy, which the Deploy workflow does.
