# Deploy Platform

`action.yml` deploys the tested Platform image to one Azure stamp in two steps:

1. **Deploy the stamp and install the Platform**: [azure/bicep-deploy](https://github.com/Azure/bicep-deploy)
   deploys [infrastructure/main.bicep](../../deploy/infrastructure/README.md) at subscription
   scope. It creates or updates the stamp's resource group and VM, and its Custom Script
   extension installs the [workload](../../deploy/workload/README.md) with the given image.
2. **Wait until the Platform answers over HTTPS**: `https://<host>/health/ready` must answer `200`
   once Caddy has its certificate.

Its `url` output is the stamp's public base URL. The Deploy workflow runs it after `azure/login`,
once per stamp.

Call `./src/platform/actions/deploy` on its own after checkout and Azure authentication in a
job authorized to deploy to the target subscription. Supply `stamp` (the stamp JSON),
`subscription-id`, `image-artifact-id` and `image-tag` for an existing tested image, and a
`github-token` with `actions:read` for the artifact. Pass `smtp-password` when the relay requires
it, and `mail-password` only for preview Mailpit access. Supply credentials through secrets,
not files in the checkout. The caller selects the stamp; no `prepare`, `build`, `test` or
`package` action is needed in the deployment job.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the stamp's resources and workload, which belong in
[deploy](../../deploy/README.md), or deciding which stamps to deploy, which the Deploy workflow does.
