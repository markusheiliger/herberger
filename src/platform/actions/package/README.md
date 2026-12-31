# Package Platform

`action.yml` saves the Platform image that [build](../build/README.md) built and
[test](../test/README.md) tested as the `platform-image` artifact, which the Deploy workflow
deploys. Build and test runs it for pull requests and pushes to `main`; artifacts of `main` are
kept for 30 days so older builds can still be deployed.

Call `./src/platform/actions/package` on its own after checkout on a runner with the tested
`herberger-platform:ci` image already loaded. To create the same archive locally from the
repository root (artifact upload requires GitHub Actions):

```bash
set -o pipefail
docker save herberger-platform:ci | gzip -1 > "${TMPDIR:-/tmp}/platform-image.tar.gz"
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building the image, which belongs in [build](../build/README.md), or
deploying it, which belongs in [deploy](../deploy/README.md).
