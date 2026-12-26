# Package Platform

From a repository-root checkout, call `uses: ./src/platform/actions/package` with no inputs.
The runner needs Docker and the tested `herberger-platform:ci` image from
[build](../build/README.md). The action saves the image as the `platform-image` Actions artifact
consumed by [deploy](../deploy/README.md). Push artifacts are kept for 30 days and other
artifacts for 7 days.

To create the same archive locally, run `docker save herberger-platform:ci | gzip -1 > platform-image.tar.gz`.
Uploading it as an Actions artifact requires a workflow run.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building the image, which belongs in [build](../build/README.md), or
deploying it, which belongs in [deploy](../deploy/README.md).
