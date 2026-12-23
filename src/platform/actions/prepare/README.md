# Prepare Platform

Run `uses: ./src/platform/actions/prepare` after checking out the repository. No build artifacts
are required. The action installs the .NET SDK selected by `global.json`, Node.js LTS, FFmpeg
with `ffprobe`, k6, and the Playwright Chromium browser with its system dependencies.

For local development, install .NET, Node.js LTS, FFmpeg and k6 on `PATH`, then run from the
repository root:

```sh
dotnet restore src/platform/Herberger.Platform.slnx
npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci
npm --prefix src/platform/src/Herberger.Platform.ManagementUi exec -- playwright install --with-deps chromium
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building or testing, which belong in [build](../build/README.md) and [test](../test/README.md).
