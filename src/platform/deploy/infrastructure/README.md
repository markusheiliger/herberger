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
| `stamp.bicep` | VM, static public IP with its Azure DNS name (`herberger-<name>-<suffix>.<region>.cloudapp.azure.com`), network security group (only HTTPS port 443 open; no SSH) and the Custom Script extension that installs the [workload](../workload/README.md) on every deployment |
| `cloud-init.yaml` | Installs Docker and Docker Compose when the VM is created |

The extension writes the workload's Compose files, Caddyfile and `install.sh`, an `operator.env`
built from the stamp's settings, and the SMTP password into a temporary folder on the VM and runs
`install.sh`. The VM downloads the tested Platform image from the build artifact with the
deploying job's token, which expires with the job. Secrets and the token travel only in the
extension's encrypted protected settings. The deployment needs only Contributor on the
subscription; it creates no role assignments.

The install script uses the unmodified base `compose.yaml` with the Caddy override for public
HTTPS on 443 (including certificate renewal via TLS-ALPN-01), and adds the SMTP authentication
override last only when the configured relay requires it. Deployment secrets are written
at runtime as key-per-file mounts, not as service environment variables.

## Limits

- Data lives on the VM's OS disk. Backups are, as for every stamp, the operator's
  responsibility.
- Azure can't change `cloud-init.yaml` on an existing VM; changes only reach new stamps.
- The public host name is the Azure DNS name; custom domains are not configured.
- Azure requires an SSH key for Linux VMs: `stamp.bicep` holds a public key whose private key was
  discarded.
- The VM image is a deployment choice, not a claim of supported host operating systems, CPU
  architectures or GPU hardware.

**Does not belong here**: what runs on the VM, which belongs in [workload](../workload/README.md),
or deciding which stamps to deploy, which the Deploy workflow does.
