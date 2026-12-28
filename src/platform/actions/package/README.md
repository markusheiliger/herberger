# Package Platform

`action.yml` saves the Platform image that [build](../build/README.md) built and
[test](../test/README.md) tested as the `platform-image` artifact, which the Deploy workflow
deploys. Build and test runs it for pull requests and pushes to `main`; artifacts of `main` are
kept for 30 days so older builds can still be deployed.

To produce the same archive locally after build and test, run from the repository root.
The Actions artifact upload itself needs a GitHub Actions run.

```bash
set -o pipefail
docker save herberger-platform:ci | gzip -1 > platform-image.tar.gz
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building the image, which belongs in [build](../build/README.md), or
deploying it, which belongs in [deploy](../deploy/README.md).
