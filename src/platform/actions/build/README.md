# Build Platform

`action.yml` checks formatting and lint, builds the Platform, then builds the Platform image from
its Dockerfile and checks it runs as a non-root user with FFmpeg and ffprobe. On pushes to `main`,
it also publishes `ghcr.io/markusheiliger/herberger-platform` with `main` and commit-SHA tags.
It runs after [prepare](../prepare/README.md).

Call `./src/platform/actions/build` after checkout when the toolchains and restored packages
are available and Docker is running. To run the same checks locally from the repository root:

```bash
set -e
dotnet format src/platform/Herberger.Platform.slnx --verify-no-changes --no-restore
dotnet build src/platform/Herberger.Platform.slnx --no-restore -warnaserror
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run lint
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run typecheck
npm --prefix src/platform/src/Herberger.Platform.ManagementUi run build
docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:ci .
test "$(docker image inspect --format '{{.Config.User}}' herberger-platform:ci)" = app
docker run --rm --entrypoint ffmpeg herberger-platform:ci -version
docker run --rm --entrypoint ffprobe herberger-platform:ci -version
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: installing toolchains, which belongs in [prepare](../prepare/README.md), or running tests, which belongs in [test](../test/README.md).
