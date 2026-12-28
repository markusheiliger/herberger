# Prepare Platform

`action.yml` installs the .NET SDK selected by `global.json`, Node.js LTS, FFmpeg with
`ffprobe`, k6, and the Platform's .NET and npm dependencies. It runs first.

To prepare locally, install those toolchains on `PATH` and start Docker. From the repository
root on Linux, restore the packages and install Chromium and its system dependencies:

```bash
dotnet restore src/platform/Herberger.Platform.slnx
npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci
(cd src/platform/src/Herberger.Platform.ManagementUi && npx playwright install --with-deps chromium)
```

FFmpeg comes from Ubuntu's `ffmpeg` package, needed by the media integration tests. `install_ffmpeg.py` keeps
apt's package lists and downloaded `.deb` files in an Actions cache tied to the runner image, because downloading
them from the Ubuntu mirror can take over 10 minutes. A new runner image downloads them once and caches them again.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building or testing, which belong in [build](../build/README.md) and [test](../test/README.md).
