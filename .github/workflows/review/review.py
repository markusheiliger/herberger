"""Act on reviews of a spec pull request: review threads become tasks, no slash commands needed.

The Implement workflow marks the pull request ready for review and requests only Copilot. Reviews of
a draft pull request are ignored: implementation is still running.

- A Copilot review requests the human assignees of the spec's issue, who decide on its findings.
- A person with write access who submits **Request changes** turns every unresolved review thread,
  Copilot's included, and the review's own text into tasks: one new `## Phase N: Review fixes`
  section in the spec's tasks.md, one task per thread with a link to it. Each thread gets a reply
  naming its task and is resolved. The spec goes back to Ready when it was Implemented, the pull
  request becomes a draft and the Implement workflow continues; once it is done, Copilot reviews again.
  Resolve a thread before requesting changes to decline its finding; reply with the reason.
- **Approve** needs nothing here: unresolved Copilot findings count as declined. The Gate workflow
  sets the `speckit/review-gate` status the ruleset requires; this workflow refreshes it too,
  because its own pushes and draft changes start no Gate run.

Only open pull requests from a `specs/<spec-id>` branch of this repository are handled. Runs with the
spec branch checked out and the workflow scripts in `workflow-source/`. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_PATH, DEFAULT_BRANCH.
"""

import json
import os
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
import gate  # noqa: E402
import tasks  # noqa: E402
from github import (COPILOT_LOGINS, STATUS_PREFIX, assignees, command_block, comment_text, from_env,  # noqa: E402
                    is_bot, label_names, summary)
from gitops import git  # noqa: E402

WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
PHASE_TITLE = "Review fixes"
WRITERS = ("admin", "maintain", "write")
IMPLEMENTING, FAILED = STATUS_PREFIX + "implementing", STATUS_PREFIX + "failed"
THREADS = """query($owner: String!, $name: String!, $number: Int!, $cursor: String) {
  repository(owner: $owner, name: $name) { pullRequest(number: $number) {
    reviewThreads(first: 100, after: $cursor) { pageInfo { hasNextPage endCursor }
      nodes { id isResolved path line originalLine comments(first: 1) { nodes { body url } } } } } } }"""
REPLY = """mutation($thread: ID!, $body: String!) {
  addPullRequestReviewThreadReply(input: {pullRequestReviewThreadId: $thread, body: $body}) { clientMutationId } }"""
RESOLVE = """mutation($thread: ID!) { resolveReviewThread(input: {threadId: $thread}) { clientMutationId } }"""


def names(logins):
    return ", ".join(f"`{login}`" for login in logins)


def unresolved_threads(github, number):
    """Every unresolved review thread of the pull request, with its first comment."""
    owner, name = github.repository.split("/")
    threads, cursor = [], None
    while True:
        data = github.graphql(THREADS, {"owner": owner, "name": name, "number": number, "cursor": cursor})
        page = data["repository"]["pullRequest"]["reviewThreads"]
        threads += [t for t in page["nodes"] if not t["isResolved"] and t["comments"]["nodes"]]
        if not page["pageInfo"]["hasNextPage"]:
            return threads
        cursor = page["pageInfo"]["endCursor"]


def describe(thread):
    """A task description for a review thread: its first comment's prose and where it points."""
    comment = thread["comments"]["nodes"][0]
    line = thread.get("line") or thread.get("originalLine")
    where = f"`{thread['path']}`" + (f" line {line}" if line else "")
    return f"{comment_text(comment['body'])} (review comment on {where}: {comment['url']})"


def review_items(github, number, review):
    """[(description, thread or None)]: each unresolved thread with prose, then the review's own text."""
    items = [(describe(t), t) for t in unresolved_threads(github, number)
             if comment_text(t["comments"]["nodes"][0]["body"])]
    text = comment_text(review.get("body"))
    if text:
        items.append((f"{text} (review: {review['html_url']})", None))
    return items


def commit_tasks(branch, spec, author, descriptions, attempts=3):
    """Append one Review fixes phase on the branch's latest commit and push; start over when the push loses
    a race. Returns (task IDs, whether the spec went from Implemented back to Ready)."""
    spec_dir = Path("specs") / spec
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    for _ in range(attempts):
        git("fetch", "origin", branch)
        git("reset", "--hard", f"origin/{branch}")
        path = spec_dir / "tasks.md"
        if not path.exists():
            return [], False
        content, ids = tasks.append(path.read_text(encoding="utf-8"), PHASE_TITLE, descriptions, reuse=False)
        path.write_text(content, encoding="utf-8", newline="")
        reopened = "**Status**: Implemented" in (spec_dir / "spec.md").read_text(encoding="utf-8")
        if reopened:
            subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", spec_dir.as_posix(), "Ready"], check=True)
        git("commit", "-am", f"Review fixes: append {ids[0]} to {ids[-1]} from @{author}\n\n"
                             + "\n".join(f"- {i} {d}" for i, d in zip(ids, descriptions))
                             + f"\n\nSpec: {spec}")
        if subprocess.run(["git", "push", "origin", f"HEAD:{branch}"]).returncode == 0:
            return ids, reopened
    raise RuntimeError(f"Could not push to `{branch}` after {attempts} attempts.")


def refresh_gate(github, number):
    """Set the review gate on the pull request's current head: GITHUB_TOKEN pushes start no Gate run."""
    return gate.update(github, github.get(f"pulls/{number}"))


def copilot_reviewed(github, pull, spec, log):
    refresh_gate(github, pull["number"])
    humans = assignees(github.spec_issues().get(spec))
    requested = github.request_reviews(pull["number"], humans, log)
    who = (f"Requested a review from {names(requested)}." if requested else
           "Request a reviewer: the spec's issue has no assignees, or they could not be requested.")
    github.comment(pull["number"], f"Copilot reviewed this pull request. {who}\n\n"
                   "Resolve the review threads you decline, with a reply saying why. Then submit **Request "
                   "changes** to turn every unresolved thread and your review's text into tasks, or "
                   "**Approve** to decline the remaining findings.")


def changes_requested(github, pull, spec, review, log, commit=commit_tasks):
    number, author = pull["number"], review["user"]["login"]
    items = review_items(github, number, review)
    if not items:
        github.comment(number, f"@{author} requested changes, but no review thread is unresolved and the review "
                               "has no text, so there is nothing to implement. Leave review comments, or write "
                               "what to change in the review, and request changes again.")
        return log("Request changes without unresolved threads or text; nothing to do.")
    ids, reopened = commit(pull["head"]["ref"], spec, author, [d for d, _ in items])
    if not ids:
        github.comment(number, f"`specs/{spec}/tasks.md` does not exist on this branch; no task was added.")
        return log("No tasks.md on the branch.")
    for task_id, (_, thread) in zip(ids, items):
        if thread:
            github.graphql(REPLY, {"thread": thread["id"], "body": f"Added as {task_id} in `specs/{spec}/tasks.md`."})
            github.graphql(RESOLVE, {"thread": thread["id"]})
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    refresh_gate(github, number)
    issue = github.spec_issues().get(spec)
    labels = label_names(issue) if issue else []
    note = (f"Added {', '.join(ids)} from @{author}'s review to `specs/{spec}/tasks.md` as one phase"
            + (" and set the spec back to Ready" if reopened else "") + "; this pull request is a draft again.")
    if issue and IMPLEMENTING in labels:
        github.dispatch("implement.yml", os.environ.get("DEFAULT_BRANCH", "main"),
                        {"issue": issue["number"], "branch": pull["head"]["ref"],
                         "reason": f"{ids[0]} to {ids[-1]} from review"})
        github.comment(number, f"{note} Implementation continues; when it is done, Copilot reviews again.")
    elif issue and FAILED in labels:
        github.comment(number, f"{note} Implementation is stopped; comment to continue:\n\n" + command_block("/retry"))
    else:
        github.comment(number, f"{note} Implementation is not running on GitHub for this spec.")
    return log(f"Added {', '.join(ids)} from the review of @{author}.")


def handle(github, event, log, commit=commit_tasks):
    review, pull = event["review"], event["pull_request"]
    branch = pull["head"]["ref"]
    if not branch.startswith("specs/") or pull["head"]["repo"]["full_name"] != github.repository \
            or pull.get("state") != "open":
        return log("Not an open spec pull request; ignored.")
    if pull.get("draft"):
        return log("The pull request is a draft: implementation is running, so the review is ignored.")
    spec, user = branch[len("specs/"):], review["user"]
    if user["login"] in COPILOT_LOGINS:
        return copilot_reviewed(github, pull, spec, log)
    if is_bot(user) or (review.get("state") or "").lower() != "changes_requested":
        return log(f"Review by `{user['login']}` ({review.get('state')}) needs no action.")
    permission = github.get(f"collaborators/{user['login']}/permission").get("permission")
    if permission not in WRITERS:
        return log(f"@{user['login']} has `{permission}` access; review tasks need write access. Ignored.")
    return changes_requested(github, pull, spec, review, log, commit)


def main():
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    lines = []

    def log(message):
        print(message)
        lines.append(message)

    handle(from_env(agent="speckit-review"), event, log)
    summary("Review", lines)
    return 0


if __name__ == "__main__":
    sys.exit(main())
