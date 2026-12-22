"""Install the Spec Kit CLI that a spec branch was initialized with, before the agent starts.

Runs in the agent job from the default branch, before the pull request branch is checked out:

  specify.py prepare   Read `.specify/integration.json` from `origin/specs/<SPEC>`, install that
                       `specify` release with the current Python, and fail when an installed
                       extension in `.specify/extensions/` differs from its source under
                       `extensions/` on that branch. Exports SPECIFY_FEATURE_DIRECTORY and
                       SPECIFY_FEATURE_NO_PERSIST to GITHUB_ENV, so Spec Kit commands and extension
                       scripts use the spec without rewriting `.specify/feature.json`. Finally checks
                       out `specs/<SPEC>`: gh-aw checks out the default branch for a dispatched run,
                       and the agent must work on the spec branch it pushes to.

The CLI lands next to the Python interpreter in the runner tool cache, which gh-aw puts on the
agent's PATH. Environment: SPEC, GITHUB_ENV. Standard library only.
"""

import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

SPEC_KIT = "https://github.com/github/spec-kit.git"
SPEC_ID = re.compile(r"^\d{8}-\d{6}-[a-z0-9]+(?:-[a-z0-9]+)*$")
VERSION = re.compile(r"^\d+\.\d+\.\d+$")
SYNC_SCRIPT = Path(__file__).resolve().parents[2] / "hooks" / "sync-extensions.py"


def spec_kit_version(integration_text):
    """The Spec Kit version recorded by `specify init` in `.specify/integration.json`."""
    version = str(json.loads(integration_text).get("version") or "")
    if not VERSION.match(version):
        raise ValueError(f"`.specify/integration.json` has no valid Spec Kit version: `{version}`.")
    return version


def load_sync():
    spec = importlib.util.spec_from_file_location("sync_extensions", SYNC_SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def stale_extensions(root, sync):
    """IDs of installed extensions whose source under extensions/ differs from the installed copy."""
    try:
        registry = json.loads((root / ".specify" / "extensions" / ".registry").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return []
    installed = set(registry.get("extensions", {}))
    stale = []
    for manifest in sorted((root / "extensions").glob("*/extension.yml")):
        ext_id = sync.extension_id(manifest)
        if ext_id in installed and sync.is_stale(manifest.parent, root / ".specify" / "extensions" / ext_id):
            stale.append(ext_id)
    return stale


def _run(*args, cwd=None):
    return subprocess.run(list(args), cwd=cwd, check=True, capture_output=True, text=True,
                          encoding="utf-8", errors="replace").stdout


def install(version):
    _run(sys.executable, "-m", "pip", "install", "--quiet", "--disable-pip-version-check",
         f"specify-cli @ git+{SPEC_KIT}@v{version}")
    specify = shutil.which("specify") or str(Path(sys.executable).parent / "specify")
    installed = re.search(r"\d+\.\d+\.\d+", _run(specify, "--version"))
    if not installed or installed.group() != version:
        raise RuntimeError(f"Installed specify reports `{installed and installed.group()}`, expected `{version}`.")
    return specify


def prepare():
    spec = os.environ.get("SPEC", "")
    if not SPEC_ID.match(spec):
        raise ValueError(f"`{spec}` is not a spec ID.")
    with tempfile.TemporaryDirectory() as temp:
        tree = Path(temp) / "spec-branch"
        _run("git", "worktree", "add", "--detach", str(tree), f"origin/specs/{spec}")
        try:
            version = spec_kit_version((tree / ".specify" / "integration.json").read_text(encoding="utf-8"))
            stale = stale_extensions(tree, load_sync())
        finally:
            _run("git", "worktree", "remove", "--force", str(tree))
    if stale:
        for ext_id in stale:
            print(f"::error::Extension `{ext_id}` in `.specify/extensions/` differs from `extensions/{ext_id}` on "
                  f"`specs/{spec}`. Run `specify extension add --dev --force extensions/{ext_id}` and push.")
        return 1
    specify = install(version)
    with open(os.environ["GITHUB_ENV"], "a", encoding="utf-8") as handle:
        handle.write(f"SPECIFY_FEATURE_DIRECTORY=specs/{spec}\nSPECIFY_FEATURE_NO_PERSIST=1\n")
    _run("git", "checkout", "-B", f"specs/{spec}", "--track", f"origin/specs/{spec}")
    print(f"Installed specify {version} at {specify} and checked out `specs/{spec}`.")
    return 0


if __name__ == "__main__":
    if sys.argv[1:] != ["prepare"]:
        print(__doc__)
        sys.exit(2)
    try:
        sys.exit(prepare())
    except (ValueError, RuntimeError, OSError, subprocess.CalledProcessError) as error:
        print(f"::error::{error} {getattr(error, 'stderr', '') or ''}".strip())
        sys.exit(1)
