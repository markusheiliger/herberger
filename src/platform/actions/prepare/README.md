# Prepare Platform

Call `./src/platform/actions/prepare` after checkout. It installs the .NET SDK selected by
`global.json`, Node.js LTS, FFmpeg (including `ffprobe`) and k6, then restores packages and
installs Playwright Chromium with its OS dependencies. It does not require a prior Platform
action.

FFmpeg comes from Ubuntu's `ffmpeg` package, needed by the media integration tests. `install_ffmpeg.py` keeps
apt's package lists and downloaded `.deb` files in an Actions cache tied to the runner image, because downloading
them from the Ubuntu mirror can take over 10 minutes. A new runner image downloads them once and caches them again.

For a local run, install the same toolchains on `PATH` (see the
[k6 installation guide](https://grafana.com/docs/k6/latest/set-up/install-k6/)). Then run these
commands from the repository root:

```bash
dotnet restore src/platform/Herberger.Platform.slnx
npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci
(cd src/platform/src/Herberger.Platform.ManagementUi && npx playwright install --with-deps chromium)
```

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building or testing, which belong in [build](../build/README.md) and [test](../test/README.md).
