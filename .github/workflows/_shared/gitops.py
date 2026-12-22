"""Commit and push from a workflow checkout, rebasing when the branch moved. Standard library only."""

import subprocess


def git(*args):
    subprocess.run(["git", *args], check=True)


def commit_and_push(branch, message, attempts=3):
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    git("commit", "-am", message)
    for attempt in range(attempts):
        if subprocess.run(["git", "push", "origin", f"HEAD:{branch}"]).returncode == 0:
            return
        if attempt + 1 < attempts:
            git("pull", "--rebase", "origin", branch)
    raise RuntimeError(f"Could not push to `{branch}`.")
