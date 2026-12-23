"""`/task <text>`: add review tasks to the spec's tasks.md and continue implementation.

Every line starting with `/task` adds one task; the lines after it, up to the next `/task` line,
continue its text. In an inline review comment, a bare `/task` reply adopts the text of the comment
it answers. Each task is appended as `- [ ] T### <text>` with a link to its comment under
`## Phase N: Review tasks`. Then the spec goes back to Ready when it was Implemented, the commit is
pushed to the pull request branch, the pull request becomes a draft and the Spec Kit implement
workflow is dispatched. Implement's concurrency group keeps one run at a time, so dispatching while
a run is active is safe.
"""

import re
import subprocess
import sys
from pathlib import Path

import tasks
from github import IMPLEMENT_GITHUB, STATUS_PREFIX, command_block, comment_text, label_names
from gitops import git

WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
USAGE = ("Write each task on its own `/task` line, for example:\n\n"
         + command_block("/task Validate the email address\n/task Log rejected addresses")
         + "\n\nIn a code review, reply with a bare `/task` to turn the comment you answer into a task.")
COMMAND = re.compile(r"^\s*/task\b", re.IGNORECASE)


def split(body):
    """Return the text of every `/task` line in a comment, with its continuation lines."""
    texts = []
    for line in (body or "").splitlines():
        if COMMAND.match(line):
            texts.append(COMMAND.sub("", line, count=1))
        elif texts:
            texts[-1] += "\n" + line
    return [" ".join(text.split()) for text in texts]


def describe(text, comment):
    if not comment.get("path"):
        return f"{' '.join(text.split())} (pull request comment: {comment['html_url']})"
    line = comment.get("line") or comment.get("original_line")
    where = f"`{comment['path']}`" + (f" line {line}" if line else "")
    return f"{' '.join(text.split())} (review comment on {where}: {comment['html_url']})"


def descriptions(context):
    """Return the task descriptions a comment asks for; a bare reply adopts the comment it answers."""
    comment = context.comment
    texts = split(comment.get("body"))
    if any(texts):
        return [describe(text, comment) for text in texts if text]
    parent_id = comment.get("in_reply_to_id")
    if context.event_name == "pull_request_review_comment" and parent_id:
        parent = context.github.get(f"pulls/comments/{parent_id}")
        text = comment_text(parent.get("body"))
        return [describe(text, parent)] if text else []
    return []


def commit_tasks(context, spec_dir, items, attempts=3):
    """Append the tasks on the branch's latest commit and push; start over when the push loses a race."""
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    for attempt in range(attempts):
        git("fetch", "origin", context.branch)
        git("reset", "--hard", f"origin/{context.branch}")
        path = spec_dir / "tasks.md"
        if not path.exists():
            return None, False
        content, ids = tasks.append(path.read_text(encoding="utf-8"), "Review tasks", items)
        path.write_text(content, encoding="utf-8", newline="")
        reopened = "**Status**: Implemented" in (spec_dir / "spec.md").read_text(encoding="utf-8")
        if reopened:
            subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", spec_dir.as_posix(), "Ready"], check=True)
        noun = "task" if len(ids) == 1 else "tasks"
        git("commit", "-am", f"Add review {noun} {', '.join(ids)} from @{context.author}\n\nSpec: {context.spec}")
        if subprocess.run(["git", "push", "origin", f"HEAD:{context.branch}"]).returncode == 0:
            return ids, reopened
    raise RuntimeError(f"Could not push to `{context.branch}` after {attempts} attempts.")


def handle(context, text):
    items = descriptions(context)
    if not items:
        context.reply(USAGE)
        return
    spec_dir = Path("specs") / context.spec
    path = spec_dir / "tasks.md"
    ids, reopened = commit_tasks(context, spec_dir, items)
    if not ids:
        context.reply(f"`{path.as_posix()}` does not exist on this branch; no task was added.")
        return

    github, pull = context.github, context.pull
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    issue = github.spec_issues().get(context.spec)
    labels = label_names(issue) if issue else []
    note = f"Added {', '.join(ids)} to `{path.as_posix()}`" + (" and set the spec back to Ready" if reopened else "")
    if issue and STATUS_PREFIX + "implementing" in labels:
        github.dispatch("speckit-implement.yml", context.default_branch,
                        {"issue": issue["number"], "branch": context.branch,
                         "reason": f"{', '.join(ids)} from review", "converged": "false"})
        context.reply(f"{note}. Implementation continues; when it is done, Copilot reviews this pull request again.")
    elif issue and STATUS_PREFIX + "failed" in labels:
        context.reply(f"{note}. Implementation is stopped; comment on this pull request to continue:\n\n"
                      + command_block("/retry"))
    else:
        hint = "" if IMPLEMENT_GITHUB in labels else " Implement it locally, or add `speckit:implement:github`."
        context.reply(f"{note}.{hint}")
