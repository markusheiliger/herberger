"""Remove preview stamps from the TEST subscription.

  cleanup.py teardown   removes the preview of pull request PR (when it closes)
  cleanup.py sweep      removes every preview whose pull request is no longer open

Only resource groups named rg-herberger-pr-<number> and tagged herberger-kind=preview are ever
deleted. Deletion is started and not awaited.

Environment: PR (teardown), GITHUB_REPOSITORY and GH_TOKEN (sweep).
Standard library only; needs a logged-in Azure CLI and, for sweep, the GitHub CLI.
"""

import json
import os
import re
import shutil
import subprocess
import sys

PREVIEW = re.compile(r"^rg-herberger-pr-(\d+)$")
AZ = shutil.which("az") or "az"


def previews(groups):
    """Map pull request numbers to their preview resource groups."""
    found = {}
    for group in groups:
        match = PREVIEW.match(group.get("name", ""))
        if match and (group.get("tags") or {}).get("herberger-kind") == "preview":
            found[int(match.group(1))] = group["name"]
    return found


def stale(found, is_open):
    return sorted(name for pr, name in found.items() if not is_open(pr))


def resource_groups():
    result = subprocess.run([AZ, "group", "list", "--tag", "herberger-kind=preview", "--output", "json"],
                            capture_output=True, text=True, encoding="utf-8", check=True)
    return json.loads(result.stdout)


def delete(name):
    print(f"Deleting {name}")
    subprocess.run([AZ, "group", "delete", "--name", name, "--yes", "--no-wait"], check=True)


def pull_is_open(repository, pr):
    result = subprocess.run(["gh", "api", f"repos/{repository}/pulls/{pr}", "--jq", ".state"],
                            capture_output=True, text=True, encoding="utf-8", check=True)
    return result.stdout.strip() == "open"


def main():
    mode = sys.argv[1] if len(sys.argv) > 1 else ""
    found = previews(resource_groups())
    if mode == "teardown":
        pr = os.environ.get("PR", "")
        if not pr.isdigit():
            print(f"error: invalid pull request number {pr!r}")
            return 1
        names = [found[int(pr)]] if int(pr) in found else []
    elif mode == "sweep":
        repository = os.environ["GITHUB_REPOSITORY"]
        names = stale(found, lambda pr: pull_is_open(repository, pr))
    else:
        print("usage: cleanup.py teardown|sweep")
        return 2
    for name in names:
        delete(name)
    print(f"Removed {len(names)} preview(s).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
