"""Reinstall dev Spec Kit extensions whose source under extensions/ changed.

Run from the repository root. For each extensions/<dir> with an extension.yml whose
extension ID is already installed, compare the source files with the installed copy in
.specify/extensions/<id> and run `specify extension add --dev --force` when they differ.
Never fails the session: problems are reported on stderr and the exit code is always 0.
"""

import filecmp
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path.cwd()
SOURCE_ROOT = ROOT / "extensions"
INSTALL_ROOT = ROOT / ".specify" / "extensions"
IGNORED = {"__pycache__", ".specify-dev"}


def files(base: Path) -> set[str]:
    return {
        p.relative_to(base).as_posix()
        for p in base.rglob("*")
        if p.is_file() and not IGNORED.intersection(p.relative_to(base).parts)
    }


def extension_id(manifest: Path) -> str | None:
    match = re.search(r"^extension:\s*\n(?:[ \t]+.*\n)*?[ \t]+id:\s*[\"']?([\w.-]+)", manifest.read_text(encoding="utf-8"), re.M)
    return match.group(1) if match else None


def is_stale(source: Path, installed: Path) -> bool:
    source_files = files(source)
    if source_files != files(installed):
        return True
    return any(not filecmp.cmp(source / f, installed / f, shallow=False) for f in source_files)


def main() -> None:
    if not SOURCE_ROOT.is_dir():
        return
    registry_path = INSTALL_ROOT / ".registry"
    try:
        installed_ids = set(json.loads(registry_path.read_text(encoding="utf-8")).get("extensions", {}))
    except (OSError, ValueError):
        return
    specify = shutil.which("specify")
    for manifest in sorted(SOURCE_ROOT.glob("*/extension.yml")):
        source = manifest.parent
        ext_id = extension_id(manifest)
        if not ext_id or ext_id not in installed_ids:
            continue
        if not is_stale(source, INSTALL_ROOT / ext_id):
            continue
        if not specify:
            print(f"sync-extensions: '{ext_id}' changed, but the specify CLI is not on PATH.", file=sys.stderr)
            continue
        result = subprocess.run(
            [specify, "extension", "add", "--dev", "--force", str(source.resolve())],
            capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        if result.returncode == 0:
            print(f"sync-extensions: reinstalled '{ext_id}' from {source.relative_to(ROOT).as_posix()}.")
        else:
            print(f"sync-extensions: reinstalling '{ext_id}' failed:\n{result.stdout}{result.stderr}", file=sys.stderr)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:  # noqa: BLE001 - a hook must never break the session
        print(f"sync-extensions: {error}", file=sys.stderr)
    sys.exit(0)
