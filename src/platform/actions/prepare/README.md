# Prepare Platform

From a repository-root checkout on a GitHub-hosted Ubuntu runner, call
`uses: ./src/platform/actions/prepare` with no inputs. It installs the SDK from `global.json`,
Node.js LTS, FFmpeg (including `ffprobe`) and k6, restores the solution, runs `npm ci`, and
installs Chromium and its system dependencies for Playwright.

With the same toolchains installed locally, run from the repository root:

```bash
dotnet restore src/platform/Herberger.Platform.slnx
npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci
npm --prefix src/platform/src/Herberger.Platform.ManagementUi exec -- playwright install --with-deps chromium
```

FFmpeg comes from Ubuntu's `ffmpeg` package, needed by the media integration tests. `install_ffmpeg.py` keeps
apt's package lists and downloaded `.deb` files in an Actions cache tied to the runner image, because downloading
them from the Ubuntu mirror can take over 10 minutes. A new runner image downloads them once and caches them again.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building or testing, which belong in [build](../build/README.md) and [test](../test/README.md).
