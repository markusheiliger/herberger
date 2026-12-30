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
- **Approve** needs nothing here: unresolved Copilot findings count as declined.

Item threads: the Implement workflow opens one thread per open spec decision (learnings.md) and per
`needs human verification` check (ledger.md), each starting with a `speckit-item` marker. When a
person with write access submits **Request changes** or **Approve**, every resolved item thread is
recorded in the same commit: a decision gets its replies as `- **Answer**: …` (without a reply:
accepted as implemented), a check's ledger row becomes `verified by reviewer` with the replies as
evidence. **Request changes** also turns an unresolved decision into a task that follows its replies
(or the decision's recommendation, without one) and records that task as its answer, and an
unresolved check with replies into a task; an unresolved check without a reply stays open. Each
handled item thread gets a reply, so a later review does not handle it again.

Only open pull requests from a `specs/<spec-id>` branch of this repository are handled. Runs with the
spec branch checked out and the workflow scripts in `workflow-source/`. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_PATH, DEFAULT_BRANCH.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
import tasks  # noqa: E402
from github import (COPILOT_LOGINS, ITEM, STATUS_PREFIX, assignees, command_block, comment_text,  # noqa: E402
                    from_env, is_bot, label_names, summary)
from gitops import git  # noqa: E402

WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
PHASE_TITLE = "Review fixes"
WRITERS = ("admin", "maintain", "write")
IMPLEMENTING, FAILED = STATUS_PREFIX + "implementing", STATUS_PREFIX + "failed"
VERIFIED = "verified by reviewer"
ACCEPTED = "Accepted as implemented."
THREADS = """query($owner: String!, $name: String!, $number: Int!, $cursor: String) {
  repository(owner: $owner, name: $name) { pullRequest(number: $number) {
    reviewThreads(first: 100, after: $cursor) { pageInfo { hasNextPage endCursor }
      nodes { id isResolved path line originalLine
        comments(first: 100) { nodes { body url author { login __typename } } } } } } } }"""
REPLY = """mutation($thread: ID!, $body: String!) {
  addPullRequestReviewThreadReply(input: {pullRequestReviewThreadId: $thread, body: $body}) { clientMutationId } }"""
RESOLVE = """mutation($thread: ID!) { resolveReviewThread(input: {threadId: $thread}) { clientMutationId } }"""


def names(logins):
    return ", ".join(f"`{login}`" for login in logins)


def review_threads(github, number):
    """Every review thread of the pull request that has a comment."""
    owner, name = github.repository.split("/")
    threads, cursor = [], None
    while True:
        data = github.graphql(THREADS, {"owner": owner, "name": name, "number": number, "cursor": cursor})
        page = data["repository"]["pullRequest"]["reviewThreads"]
        threads += [t for t in page["nodes"] if t["comments"]["nodes"]]
        if not page["pageInfo"]["hasNextPage"]:
            return threads
        cursor = page["pageInfo"]["endCursor"]


def unresolved_threads(github, number):
    return [t for t in review_threads(github, number) if not t["isResolved"]]


def by_bot(comment):
    author = comment.get("author") or {}
    return author.get("__typename") == "Bot" or is_bot({"login": author.get("login", "")})


def thread_item(thread):
    """(kind, ID) of a thread the Implement workflow opened for an item to settle, or None."""
    match = ITEM.match(thread["comments"]["nodes"][0]["body"] or "")
    return (match.group(1), match.group(2)) if match else None


def replies(thread):
    """The prose of the replies people wrote in a thread, as one line."""
    return " ".join(text for c in thread["comments"]["nodes"][1:] if not by_bot(c) and (text := comment_text(c["body"])))


def handled(thread):
    """True once this workflow replied in the thread: its item was recorded or became a task."""
    return any(by_bot(c) for c in thread["comments"]["nodes"][1:])


def where(thread):
    comment = thread["comments"]["nodes"][0]
    line = thread.get("line") or thread.get("originalLine")
    return f"review comment on `{thread['path']}`" + (f" line {line}" if line else "") + f": {comment['url']}"


def describe(thread):
    """A task description for a review thread: its first comment's prose and where it points."""
    comment = thread["comments"]["nodes"][0]
    return f"{comment_text(re.sub(r'<!--.*?-->', '', comment['body'] or '', flags=re.DOTALL))} ({where(thread)})"


def describe_item(thread, item_id):
    """The task an unresolved item thread becomes: the reviewer's replies, or the item itself."""
    answer = replies(thread)
    return f"{item_id}: {answer} ({where(thread)})" if answer else describe(thread)


def review_items(github, number, review, approved=False):
    """([(description, thread or None, item or None)], [(kind, ID, answer, thread)]): the tasks to add, each
    unresolved thread with prose then the review's own text, and the resolved item threads to record.
    Item threads already handled are skipped. An approval adds no tasks."""
    items, records = [], []
    for thread in review_threads(github, number):
        item = thread_item(thread)
        if item and handled(thread):
            continue
        if item and thread["isResolved"]:
            records.append((*item, replies(thread), thread))
        elif approved or thread["isResolved"]:
            continue
        elif item:
            if item[0] == "decision" or replies(thread):
                items.append((describe_item(thread, item[1]), thread, item))
        elif comment_text(thread["comments"]["nodes"][0]["body"]):
            items.append((describe(thread), thread, None))
    text = comment_text(review.get("body"))
    if text and not approved:
        items.append((f"{text} (review: {review['html_url']})", None, None))
    return items, records


def cell(text):
    return " ".join(text.replace("|", "/").split())


def record_decision(text, item_id, answer):
    """learnings.md with `- **Answer**: …` appended to the open spec decision `item_id`, unless it has one."""
    match = re.search(rf"^### {re.escape(item_id)}:.*?(?=^#|\Z)", text, re.MULTILINE | re.DOTALL)
    if not match or "**Answer**" in match.group(0):
        return text
    entry = match.group(0).rstrip()
    return text[:match.start()] + f"{entry}\n- **Answer**: {answer}\n" + ("\n" if text[match.end():] else "") \
        + text[match.end():]


def record_check(text, item_id, evidence):
    """ledger.md with the `needs human verification` row of `item_id` marked verified by a reviewer."""
    lines = text.split("\n")
    for index, line in enumerate(lines):
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if line.lstrip().startswith("|") and len(cells) >= 4 and cells[0] == item_id \
                and cells[1] == "needs human verification":
            lines[index] = f"| {item_id} | {VERIFIED} | {cell(evidence)} | {cells[3]} |"
    return "\n".join(lines)


def record(spec_dir, answers, ids, author):
    """Write each (kind, ID, answer, thread, task index or None) into learnings.md or ledger.md."""
    for kind, item_id, answer, thread, task in answers:
        url = thread["comments"]["nodes"][0]["url"]
        if task is not None:
            answer = f"{answer or 'Follow the recommendation.'} Became {ids[task]}"
        text = f"{cell(answer or ACCEPTED).rstrip('.')}. (@{author}: {url})"
        name = "learnings.md" if kind == "decision" else "ledger.md"
        path = spec_dir / name
        if path.exists():
            content = path.read_text(encoding="utf-8")
            content = record_decision(content, item_id, text) if kind == "decision" else record_check(
                content, item_id, text)
            path.write_text(content, encoding="utf-8", newline="")


def commit_review(branch, spec, author, descriptions, answers=(), attempts=3):
    """On the branch's latest commit, append one Review fixes phase for `descriptions` and record `answers`
    (see `record`), in one commit, and push; start over when the push loses a race. Returns (task IDs,
    whether the spec went from Implemented back to Ready); ([], False) when tasks.md is missing."""
    spec_dir = Path("specs") / spec
    git("config", "user.name", "github-actions[bot]")
    git("config", "user.email", "41898282+github-actions[bot]@users.noreply.github.com")
    for _ in range(attempts):
        git("fetch", "origin", branch)
        git("reset", "--hard", f"origin/{branch}")
        path = spec_dir / "tasks.md"
        if not path.exists():
            return [], False
        ids, reopened = [], False
        if descriptions:
            content, ids = tasks.append(path.read_text(encoding="utf-8"), PHASE_TITLE, descriptions, reuse=False)
            path.write_text(content, encoding="utf-8", newline="")
            reopened = "**Status**: Implemented" in (spec_dir / "spec.md").read_text(encoding="utf-8")
            if reopened:
                subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", spec_dir.as_posix(), "Ready"],
                               check=True)
        record(spec_dir, answers, ids, author)
        recorded = [f"- {kind} {item_id}" for kind, item_id, *_ in answers]
        if ids:
            message = (f"Review fixes: append {ids[0]} to {ids[-1]} from @{author}\n\n"
                       + "\n".join(f"- {i} {d}" for i, d in zip(ids, descriptions)))
            if recorded:
                message += "\n\nRecorded answers:\n" + "\n".join(recorded)
        else:
            message = f"Review answers: record {len(answers)} from @{author}\n\n" + "\n".join(recorded)
        if not subprocess.run(["git", "status", "--porcelain", "--untracked-files=no"], capture_output=True,
                              text=True, check=True).stdout.strip():
            return ids, reopened
        git("commit", "-am", message + f"\n\nSpec: {spec}")
        if subprocess.run(["git", "push", "origin", f"HEAD:{branch}"]).returncode == 0:
            return ids, reopened
    raise RuntimeError(f"Could not push to `{branch}` after {attempts} attempts.")


commit_tasks = commit_review


def copilot_reviewed(github, pull, spec, log):
    humans = assignees(github.spec_issues().get(spec))
    requested = github.request_reviews(pull["number"], humans, log)
    who = (f"Requested a review from {names(requested)}." if requested else
           "Request a reviewer: the spec's issue has no assignees, or they could not be requested.")
    github.comment(pull["number"], f"Copilot reviewed this pull request. {who}\n\n"
                   "Resolve the review threads you decline, with a reply saying why. Then submit **Request "
                   "changes** to turn every unresolved thread and your review's text into tasks, or "
                   "**Approve** to decline the remaining findings.")


def reply_recorded(github, spec, records):
    for kind, _, _, thread in records:
        name = "learnings.md" if kind == "decision" else "ledger.md"
        github.graphql(REPLY, {"thread": thread["id"], "body": f"Recorded in `specs/{spec}/{name}`."})


def approved(github, pull, spec, review, log, commit=commit_review):
    number, author = pull["number"], review["user"]["login"]
    _, records = review_items(github, number, review, approved=True)
    if not records:
        return log(f"Approval by @{author}; no resolved item thread to record.")
    commit(pull["head"]["ref"], spec, author, [], [(k, i, a, t, None) for k, i, a, t in records])
    reply_recorded(github, spec, records)
    github.comment(number, f"Recorded {len(records)} answer(s) from @{author}'s approval: "
                           + ", ".join(i for _, i, _, _ in records) + ".")
    return log(f"Recorded {len(records)} answer(s) from the approval of @{author}.")


def changes_requested(github, pull, spec, review, log, commit=commit_review):
    number, author = pull["number"], review["user"]["login"]
    items, records = review_items(github, number, review)
    if not items and not records:
        github.comment(number, f"@{author} requested changes, but no review thread is unresolved and the review "
                               "has no text, so there is nothing to implement. Leave review comments, or write "
                               "what to change in the review, and request changes again.")
        return log("Request changes without unresolved threads or text; nothing to do.")
    answers = [(k, i, a, t, None) for k, i, a, t in records]
    answers += [(item[0], item[1], replies(thread), thread, index) for index, (_, thread, item) in enumerate(items)
                if item and item[0] == "decision"]
    ids, reopened = commit(pull["head"]["ref"], spec, author, [d for d, _, _ in items], answers)
    if items and not ids:
        github.comment(number, f"`specs/{spec}/tasks.md` does not exist on this branch; no task was added.")
        return log("No tasks.md on the branch.")
    reply_recorded(github, spec, records)
    if not ids:
        github.comment(number, f"Recorded {len(records)} answer(s) from @{author}'s review: "
                               + ", ".join(i for _, i, _, _ in records) + ". No review thread is left to "
                               "implement.")
        return log(f"Recorded {len(records)} answer(s) from the review of @{author}.")
    for task_id, (_, thread, _) in zip(ids, items):
        if thread:
            github.graphql(REPLY, {"thread": thread["id"], "body": f"Added as {task_id} in `specs/{spec}/tasks.md`."})
            github.graphql(RESOLVE, {"thread": thread["id"]})
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    issue = github.spec_issues().get(spec)
    labels = label_names(issue) if issue else []
    note = (f"Added {', '.join(ids)} from @{author}'s review to `specs/{spec}/tasks.md` as one phase"
            + (f" and recorded {len(records)} answer(s)" if records else "")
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


def handle(github, event, log, commit=commit_review):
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
    state = (review.get("state") or "").lower()
    if is_bot(user) or state not in ("changes_requested", "approved"):
        return log(f"Review by `{user['login']}` ({review.get('state')}) needs no action.")
    permission = github.get(f"collaborators/{user['login']}/permission").get("permission")
    if permission not in WRITERS:
        return log(f"@{user['login']} has `{permission}` access; review answers and tasks need write access. "
                   "Ignored.")
    if state == "approved":
        return approved(github, pull, spec, review, log, commit)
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
