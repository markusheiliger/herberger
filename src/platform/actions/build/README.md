# Build Platform

Run `uses: ./src/platform/actions/build` from the repository root with Docker running and the
toolchains and dependencies from [prepare](../prepare/README.md) already installed.

For the equivalent checks and build from the repository root:

```sh
dotnet format src/platform --verify-no-changes --no-restore &&
dotnet build src/platform --no-restore -warnaserror &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run lint &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run typecheck &&
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run build &&
docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:ci . &&
test "$(docker image inspect --format '{{.Config.User}}' herberger-platform:ci)" = app &&
docker run --rm --entrypoint ffmpeg herberger-platform:ci -version &&
docker run --rm --entrypoint ffprobe herberger-platform:ci -version
```

On pushes to `main`, the action also publishes `ghcr.io/markusheiliger/herberger-platform`
with `main` and commit-SHA tags using the `ghcr-token` input.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: installing toolchains, which belongs in [prepare](../prepare/README.md), or running tests, which belongs in [test](../test/README.md).
