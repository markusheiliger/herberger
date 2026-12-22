"""`/task <text>`: add a review task to the spec's tasks.md and continue implementation.

Appends `- [ ] T### <text>` with the file, line and comment link under `## Phase N: Review tasks`,
sets the spec back to Ready when it was Implemented, commits to the pull request branch, converts
the pull request to a draft and dispatches the Spec Kit implement workflow. Implement's concurrency
group keeps one run at a time, so dispatching while a run is active is safe.
"""

import subprocess
import sys
from pathlib import Path

import tasks
from github import IMPLEMENT_GITHUB, STATUS_PREFIX, label_names
from gitops import git

WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
USAGE = "Write the task after the command, for example `/task Validate the email address here`."


def describe(text, comment):
    line = comment.get("line") or comment.get("original_line")
    where = f"`{comment['path']}`" + (f" line {line}" if line else "")
    return f"{' '.join(text.split())} (review comment on {where}: {comment['html_url']})"


def commit_task(context, spec_dir, description, attempts=3):
    """Append the task on the branch's latest commit and push; start over when the push loses a race."""
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    for attempt in range(attempts):
        git("fetch", "origin", context.branch)
        git("reset", "--hard", f"origin/{context.branch}")
        path = spec_dir / "tasks.md"
        content, ids = tasks.append(path.read_text(encoding="utf-8"), "Review tasks", [description])
        path.write_text(content, encoding="utf-8", newline="")
        reopened = "**Status**: Implemented" in (spec_dir / "spec.md").read_text(encoding="utf-8")
        if reopened:
            subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", spec_dir.as_posix(), "Ready"], check=True)
        git("commit", "-am", f"{context.spec}: add review task {ids[0]} from @{context.author}")
        if subprocess.run(["git", "push", "origin", f"HEAD:{context.branch}"]).returncode == 0:
            return ids, reopened
    raise RuntimeError(f"Could not push to `{context.branch}` after {attempts} attempts.")


def handle(context, text):
    if not text:
        context.reply(USAGE)
        return
    spec_dir = Path("specs") / context.spec
    path = spec_dir / "tasks.md"
    if not path.exists():
        context.reply(f"`{path.as_posix()}` does not exist on this branch; no task was added.")
        return
    ids, reopened = commit_task(context, spec_dir, describe(text, context.comment))

    github, pull = context.github, context.pull
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    issue = github.spec_issues().get(context.spec)
    labels = label_names(issue) if issue else []
    note = f"Added {ids[0]} to `{path.as_posix()}`" + (" and set the spec back to Ready" if reopened else "")
    if issue and STATUS_PREFIX + "implementing" in labels:
        github.dispatch("speckit-implement.yml", context.default_branch,
                        {"issue": issue["number"], "branch": context.branch,
                         "reason": f"{ids[0]} from review", "converged": "false"})
        context.reply(f"{note}. Implementation continues; this pull request returns to review when it is done.")
    elif issue and STATUS_PREFIX + "failed" in labels:
        context.reply(f"{note}. Implementation is stopped; comment `/retry` on this pull request to continue.")
    else:
        hint = "" if IMPLEMENT_GITHUB in labels else " Implement it locally, or add `speckit:implement:github`."
        context.reply(f"{note}.{hint}")
