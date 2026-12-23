# Deploy Platform

Run `uses: ./src/platform/actions/deploy` from the repository root after signing in with
`azure/login`. Provide `stamp`, `subscription-id`, `image-artifact-id` from
[package](../package/README.md), `image-tag`, and a `github-token` with `actions:read` for the
artifact. Supply `smtp-password` if the relay requires one, and `mail-password` for preview mail
access. `action.yml` deploys the tested image to one Azure stamp in two steps:

1. **Deploy the stamp and install the Platform**: [azure/bicep-deploy](https://github.com/Azure/bicep-deploy)
   deploys [infrastructure/main.bicep](../../deploy/infrastructure/README.md) at subscription
   scope. It creates or updates the stamp's resource group and VM, and its Custom Script
   extension installs the [workload](../../deploy/workload/README.md) with the given image.
2. **Wait until the Platform answers over HTTPS**: `https://<host>/health/ready` must answer `200`
   once Caddy has its certificate.

Its `url` output is the stamp's public base URL. Invoke the action once per stamp.
For a local Compose stamp rather than an Azure deployment, follow the
[workload instructions](../../deploy/workload/README.md).

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the stamp's resources and workload, which belong in
[deploy](../../deploy/README.md), or deciding which stamps to deploy, which the Deploy workflow does.
