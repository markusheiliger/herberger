"""Report the facts the timestamp hook needs as one JSON object.

Standard library only. Writes nothing. Exit code 0 when the result is ``ok``,
1 when it is ``error``.
"""

import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

SPECIFY_COMMAND = "speckit.specify"
SKILL_FOLDER = "speckit-specify"


def utc_timestamp(now=None):
    instant = now() if now else datetime.now(timezone.utc)
    return instant.astimezone(timezone.utc).strftime("%Y%m%d-%H%M%S")


def _read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def numbering_settings(root):
    options = _read_json(root / ".specify" / "init-options.json")
    if not isinstance(options, dict):
        options = {}
    return options.get("feature_numbering"), options.get("branch_numbering")


def _run_specify(root):
    return subprocess.run(
        ["specify", "artifact", "info", SPECIFY_COMMAND, "--kind", "command", "--json"],
        cwd=root, capture_output=True, text=True, check=False,
    )


def _is_specify_entry(relative_path):
    parts = Path(relative_path).parts
    if len(parts) >= 2 and parts[-2] == SKILL_FOLDER and parts[-1] == "SKILL.md":
        return True
    return parts[-1].startswith(SPECIFY_COMMAND + ".") if parts else False


def _from_artifact(root, run):
    try:
        completed = run(root)
    except OSError:
        return None, "The `specify` CLI could not be run; make sure it is on PATH."
    if completed.returncode != 0:
        return None, f"`specify artifact info {SPECIFY_COMMAND}` failed: {completed.stderr.strip()}"
    try:
        info = json.loads(completed.stdout)
    except ValueError:
        return None, f"`specify artifact info {SPECIFY_COMMAND}` returned output that is not JSON."
    stack = info.get("stack") if isinstance(info, dict) else None
    active = next((layer for layer in stack or [] if isinstance(layer, dict) and layer.get("active")), None)
    if active is None:
        return None, f"`specify artifact info {SPECIFY_COMMAND}` reported no active layer."
    return active.get("sourcePath"), None


def _from_integration_manifest(root):
    integration = _read_json(root / ".specify" / "integration.json")
    name = None
    if isinstance(integration, dict):
        name = integration.get("default_integration") or integration.get("integration")
    if not name:
        return None, "No default integration is recorded in .specify/integration.json."
    manifest_path = f".specify/integrations/{name}.manifest.json"
    manifest = _read_json(root / manifest_path)
    files = manifest.get("files") if isinstance(manifest, dict) else None
    if not isinstance(files, dict):
        return None, f"The integration manifest {manifest_path} is missing or unreadable."
    for relative in sorted(files):
        if _is_specify_entry(relative):
            return relative, None
    return None, f"The {name} integration manifest lists no file for {SPECIFY_COMMAND}."


def resolve_specify_skill(root, run=_run_specify):
    path, error = _from_artifact(root, run)
    source = "artifact"
    if error is None and not path:
        path, error = _from_integration_manifest(root)
        source = "integration-manifest"
    if error is not None:
        return None, None, error
    if not (root / path).is_file():
        return None, None, f"The specify skill file {path} does not exist."
    return Path(path).as_posix(), source, None


def collect(root, environ=None, now=None, run=_run_specify):
    environ = os.environ if environ is None else environ
    feature_numbering, branch_numbering = numbering_settings(root)
    skill_path, skill_source, error = resolve_specify_skill(root, run)
    return {
        "status": "error" if error else "ok",
        "utc_timestamp": utc_timestamp(now),
        "feature_numbering": feature_numbering,
        "branch_numbering": branch_numbering,
        "explicit_feature_directory": environ.get("SPECIFY_FEATURE_DIRECTORY") or None,
        "specify_skill_path": skill_path,
        "specify_skill_source": skill_source,
        "error": error,
    }


def main():
    result = collect(Path.cwd())
    print(json.dumps(result))
    return 0 if result["status"] == "ok" else 1


if __name__ == "__main__":
    sys.exit(main())
