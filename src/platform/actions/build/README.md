# Build Platform

From a repository-root checkout, call `uses: ./src/platform/actions/build` with Docker and the
toolchains and dependencies from [prepare](../prepare/README.md) available. It stops at the
first failing check, then builds `herberger-platform:ci` and checks that the image runs as a
non-root user and contains FFmpeg and `ffprobe`. On pushes to `main` it also publishes
`ghcr.io/markusheiliger/herberger-platform` with `main` and commit-SHA tags; supply the
`ghcr-token` input with packages write permission for that invocation.

To run the quality gates and build locally from the repository root:

```bash
dotnet format src/platform --verify-no-changes
dotnet build src/platform -warnaserror
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run lint
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run typecheck
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run build
docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:ci .
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: installing toolchains, which belongs in [prepare](../prepare/README.md), or running tests, which belongs in [test](../test/README.md).
