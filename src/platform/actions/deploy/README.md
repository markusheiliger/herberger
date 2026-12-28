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

For a standalone deployment, sign in with `az login` and prepare an ARM parameters file
with the same stamp and image inputs as the action (see
[infrastructure inputs](../../deploy/infrastructure/README.md)). Keep the parameters file
outside the checkout if it contains credentials. From the repository root:

```bash
az deployment sub create --subscription "$AZURE_SUBSCRIPTION_ID" \
  --name "herberger-$STAMP_NAME" --location "$STAMP_LOCATION" \
  --template-file src/platform/deploy/infrastructure/main.bicep \
  --parameters "@$STAMP_PARAMETERS" &&
curl --fail --silent --show-error --retry 60 --retry-delay 10 --retry-all-errors \
  "https://$STAMP_HOST/health/ready"
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: the stamp's resources and workload, which belong in
[deploy](../../deploy/README.md), or deciding which stamps to deploy, which the Deploy workflow does.
