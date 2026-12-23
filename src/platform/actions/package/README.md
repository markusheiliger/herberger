# Package Platform

Run `uses: ./src/platform/actions/package` from the repository root once the
`herberger-platform:ci` image from [build](../build/README.md) is in the local Docker store and
[test](../test/README.md) has passed. The action saves the image as the `platform-image`
artifact consumed by [deploy](../deploy/README.md). Push artifacts are kept for 30 days,
and other artifacts for 7 days.

To create the same archive locally, run this from the repository root:

```sh
bash -o pipefail -c 'docker save herberger-platform:ci | gzip -1 > platform-image.tar.gz'
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building the image, which belongs in [build](../build/README.md), or
deploying it, which belongs in [deploy](../deploy/README.md).
