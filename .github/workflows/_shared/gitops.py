"""Commit and push from a workflow checkout, rebasing when the branch moved. Standard library only."""

import subprocess


def git(*args):
    subprocess.run(["git", *args], check=True)


def commit_and_push(branch, message, spec=None, attempts=3):
    """Commit tracked changes with `message`, plus a `Spec: <spec>` trailer when `spec` is given."""
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    git("commit", "-am", f"{message}\n\nSpec: {spec}" if spec else message)
    for attempt in range(attempts):
        if subprocess.run(["git", "push", "origin", f"HEAD:{branch}"]).returncode == 0:
            return
        if attempt + 1 < attempts:
            git("pull", "--rebase", "origin", branch)
    raise RuntimeError(f"Could not push to `{branch}`.")
