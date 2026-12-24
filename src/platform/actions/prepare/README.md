# Prepare Platform

`action.yml` installs the Platform's toolchains and dependencies. It runs first.

FFmpeg comes from Ubuntu's `ffmpeg` package, needed by the media integration tests. `install_ffmpeg.py` keeps
apt's package lists and downloaded `.deb` files in an Actions cache tied to the runner image, because downloading
them from the Ubuntu mirror can take over 10 minutes. A new runner image downloads them once and caches them again.

Back to the [Platform CI actions](../README.md).

**Does not belong here**: building or testing, which belong in [build](../build/README.md) and [test](../test/README.md).
