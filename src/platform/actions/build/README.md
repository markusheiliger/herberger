# Build Platform

`action.yml` checks formatting and lint, builds the Platform, then builds the Platform image from
its Dockerfile and checks it runs as a non-root user with FFmpeg and ffprobe. On pushes to `main`,
it also publishes `ghcr.io/markusheiliger/herberger-platform` with `main` and commit-SHA tags.
It runs after [prepare](../prepare/README.md).

Back to the [Platform CI actions](../README.md).

**Does not belong here**: installing toolchains, which belongs in [prepare](../prepare/README.md), or running tests, which belongs in [test](../test/README.md).
