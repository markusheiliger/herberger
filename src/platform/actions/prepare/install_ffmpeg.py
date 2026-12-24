"""Install FFmpeg from Ubuntu's packages, keeping apt's package lists and downloads in a folder that CI caches.

The slow part of `apt-get install ffmpeg` on GitHub runners is the download from the Ubuntu mirror. With the
folder restored from the cache, apt installs from it without `apt-get update` or any download.

    key      writes the cache key, tied to the runner image, to $GITHUB_OUTPUT
    install  installs FFmpeg, using and filling the folder

Standard library only; runs on Linux runners with passwordless sudo.
"""

import os
import platform
import subprocess
import sys

PACKAGE = "ffmpeg"
CACHE_VERSION = "1"


def run(*args, check=True):
    print("+", " ".join(args), flush=True)
    return subprocess.run(args, check=check).returncode == 0


def cache_key():
    # The cached packages only fit the image they were downloaded on, so a new runner image starts a new cache.
    image = os.environ.get("ImageOS") or platform.freedesktop_os_release().get("VERSION_ID", "linux")
    version = os.environ.get("ImageVersion", "unknown")
    return f"{PACKAGE}-apt-v{CACHE_VERSION}-{image}-{version}-{platform.machine()}"


def apt(folder, *args, check=True):
    return run("sudo", "DEBIAN_FRONTEND=noninteractive", "apt-get", "-o", "Acquire::Retries=5",
               "-o", f"Dir::State::Lists={folder}/lists", "-o", f"Dir::Cache::Archives={folder}/archives",
               *args, check=check)


def install(folder):
    folder = os.path.abspath(folder)
    for part in ("lists", "archives"):
        os.makedirs(os.path.join(folder, part, "partial"), exist_ok=True)
    restored = any(name != "partial" and name != "lock" for name in os.listdir(os.path.join(folder, "lists")))
    try:
        if not (restored and apt(folder, "install", "-y", "--no-install-recommends", PACKAGE, check=False)):
            if restored:
                print(f"::warning::Installing {PACKAGE} from the cached packages failed; refreshing them.", flush=True)
            apt(folder, "update")
            apt(folder, "install", "-y", "--no-install-recommends", PACKAGE)
    finally:
        # apt leaves root-owned files behind; the cache step runs as the runner user and must read the folder.
        run("sudo", "chown", "-R", f"{os.getuid()}:{os.getgid()}", folder, check=False)


def main():
    if len(sys.argv) < 2 or sys.argv[1] not in ("key", "install") or (sys.argv[1] == "install" and len(sys.argv) != 3):
        sys.exit("usage: install_ffmpeg.py key | install <folder>")
    if sys.argv[1] == "key":
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            output.write(f"key={cache_key()}\n")
    else:
        install(sys.argv[2])


if __name__ == "__main__":
    main()
