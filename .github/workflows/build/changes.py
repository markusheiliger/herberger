"""Choose which building blocks the Build workflow runs.

A block is a folder under src/ (except src/shared). It has a job with the same ID in
build.yml and the composite actions src/<block>/actions/{prepare,build,test}. The BLOCKS
value selects them:

  ?                  blocks whose files changed (default; also used when BLOCKS is empty)
  *                  every block
  platform,client    exactly these blocks

Changes under src/shared/ or to shared build files run every block. Fails when a block has no job
or is missing an action, or when BLOCKS names an unknown block. Writes `blocks=<JSON list>` to
GITHUB_OUTPUT and shows the resolved blocks in GITHUB_STEP_SUMMARY.

Environment: BLOCKS, GITHUB_EVENT_NAME, GITHUB_EVENT_PATH, GITHUB_OUTPUT, GITHUB_STEP_SUMMARY,
DEFAULT_BRANCH, TARGET_BRANCH, TARGET_SHA (a commit of TARGET_BRANCH to compare instead of its tip).
Standard library only.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

WORKFLOW = Path(".github/workflows/build.yml")
SHARED_FILES = {"Directory.Build.props", "Directory.Packages.props", "global.json", ".editorconfig",
                "docs/ux-conventions.md", ".github/workflows/build.yml"}
SHARED_PREFIXES = ("src/shared/", ".github/workflows/build/")
ZERO = "0" * 40
COMMIT = re.compile(r"^[0-9a-f]{40}$")
ACTIONS = ("prepare", "build", "test")


def blocks(root):
    return sorted(p.name for p in (root / "src").iterdir() if p.is_dir() and p.name != "shared")


def jobs(workflow_text):
    section = workflow_text.split("\njobs:", 1)[1]
    return set(re.findall(r"^  ([A-Za-z0-9_-]+):\s*$", section, re.MULTILINE))


def missing_actions(root, known):
    return [f"src/{block}/actions/{action}/action.yml" for block in known for action in ACTIONS
            if not (root / "src" / block / "actions" / action / "action.yml").is_file()]


def affected(paths, known):
    selected = set()
    for path in paths:
        if path in SHARED_FILES or path.startswith(SHARED_PREFIXES):
            return list(known)
        parts = path.split("/")
        if len(parts) > 2 and parts[0] == "src" and parts[1] in known:
            selected.add(parts[1])
    return sorted(selected)


def select(value, known, changed):
    value = (value or "?").strip()
    if value == "*":
        return list(known)
    if value == "?":
        return affected(changed(), known)
    names = sorted({name.strip() for name in value.split(",") if name.strip()})
    unknown = [name for name in names if name not in known]
    if unknown:
        raise ValueError(f"Unknown block(s): {', '.join(unknown)}. Known blocks: {', '.join(known)}.")
    return names


def git_changed(event_name, event, default_branch, target_branch="", target_sha=""):
    if target_branch:
        if not target_branch.startswith("specs/") or target_branch.count("/") != 1:
            raise ValueError(f"Invalid target branch: {target_branch}")
        if target_sha and not COMMIT.match(target_sha):
            raise ValueError(f"Invalid target commit: {target_sha}")
        subprocess.run(["git", "fetch", "--no-tags", "origin",
                        f"+refs/heads/{target_branch}:refs/remotes/origin/{target_branch}"], check=True)
        base = f"origin/{default_branch}"
        head = target_sha or f"origin/{target_branch}"
    elif event_name == "push" and event.get("before") and event["before"] != ZERO:
        base = event["before"]
    elif event_name == "push":
        return list(SHARED_FILES)
    else:
        base = f"origin/{default_branch}"
    comparison = f"{base}...{head}" if target_branch else f"{base}...HEAD"
    result = subprocess.run(["git", "diff", "--name-only", comparison], capture_output=True, text=True,
                            encoding="utf-8", check=True)
    return [line for line in result.stdout.splitlines() if line]


def main():
    root = Path.cwd()
    known = blocks(root)
    missing = sorted(set(known) - jobs(WORKFLOW.read_text(encoding="utf-8")))
    if missing:
        print(f"error: block(s) without a job in {WORKFLOW}: {', '.join(missing)}. "
              "Add a job with the folder's name.")
        return 1
    absent = missing_actions(root, known)
    if absent:
        print(f"error: missing composite action(s): {', '.join(absent)}.")
        return 1
    event_path = os.environ.get("GITHUB_EVENT_PATH")
    event = json.loads(Path(event_path).read_text(encoding="utf-8")) if event_path else {}
    try:
        selected = select(os.environ.get("BLOCKS"), known, lambda: git_changed(
            os.environ.get("GITHUB_EVENT_NAME", ""), event, os.environ.get("DEFAULT_BRANCH", "main"),
            os.environ.get("TARGET_BRANCH", ""), os.environ.get("TARGET_SHA", "")))
    except ValueError as error:
        print(f"error: {error}")
        return 1
    print(f"Blocks: {', '.join(selected) or 'none'}")
    output = os.environ.get("GITHUB_OUTPUT")
    if output:
        with open(output, "a", encoding="utf-8") as handle:
            handle.write(f"blocks={json.dumps(selected)}\n")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as handle:
            handle.write(f"## Build and Test - {' | '.join(selected) or 'No blocks'}\n\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
