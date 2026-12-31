"""Act on reviews of a spec pull request: review threads become tasks, no slash commands needed.

The Implement workflow hands the pull request over once Build passed. While an open spec decision or
human check is left, it stays a draft with the `speckit:handoff` label: only the item threads count
(see below), and once none is left this workflow marks the spec Implemented, the pull request ready for
review and requests only Copilot. Without items Implement does that itself. Reviews of any other draft
pull request are ignored: implementation is still running.

- A Copilot review requests the human assignees of the spec's issue, who decide on its findings.
- A person with write access who submits **Request changes** turns every unresolved review thread,
  Copilot's included, and the review's own text into tasks: one new `## Phase N: Review fixes`
  section in the spec's tasks.md, one task per thread with a link to it. Each thread gets a reply
  naming its task and is resolved. The spec goes back to Ready when it was Implemented, the pull
  request becomes a draft and the Implement workflow continues; once it is done, Copilot reviews again.
  Resolve a thread before requesting changes to decline its finding; reply with the reason.
- **Approve** needs nothing here: unresolved Copilot findings count as declined.

Item threads: the Implement workflow opens one thread per open spec decision (learnings.md) and per
`needs human verification` check (ledger.md), each starting with a `speckit-item` marker and a
recommended command (see `_shared/items.py`). The command in a reply says how the item is settled;
resolving the thread says the reviewer is done with it. When a person with write access submits a
review, with any verdict, every resolved item thread with a command is applied in one commit with the
review's tasks:

- `/answer <text>` (decision): `- **Answer**: …` under the decision in learnings.md.
- `/issue <title>` + body (decision): a follow-up spec issue, recorded as the decision's answer.
- `/confirm <evidence>`, `/defer <reason>` (check): the ledger row becomes `confirmed by reviewer` or
  `deferred by reviewer`, with the text as its evidence.
- `/task <change>` (either): a task in the Review fixes phase; a decision records it as its answer.
  On a handed-over draft, a task removes the handoff label and implementation continues; Implement
  hands the pull request over again once it is done.

A resolved item thread without a valid command is reopened with a reply saying why; a command in an
unresolved thread waits, with a reply saying so once. An applied thread gets a reply carrying the
`speckit-applied` marker, so a later review does not apply it again. Item threads never become tasks
without `/task`. No command edits spec.md, the plan artifacts or an existing task.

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
import items  # noqa: E402
import tasks  # noqa: E402
from github import (COPILOT_LOGINS, HANDOFF_LABEL, ITEM, STATUS_PREFIX, assignees, command_block,  # noqa: E402
                    comment_text, from_env, is_bot, label_names, summary)
from gitops import git  # noqa: E402

WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
PHASE_TITLE = "Review fixes"
WRITERS = ("admin", "maintain", "write")
IMPLEMENTING, FAILED = STATUS_PREFIX + "implementing", STATUS_PREFIX + "failed"
APPLIED = "<!-- speckit-applied -->"
PENDING = "<!-- speckit-pending: {} -->"
FILES = {"decision": "learnings.md", "check": "ledger.md"}
THREADS = """query($owner: String!, $name: String!, $number: Int!, $cursor: String) {
  repository(owner: $owner, name: $name) { pullRequest(number: $number) {
    reviewThreads(first: 100, after: $cursor) { pageInfo { hasNextPage endCursor }
      nodes { id isResolved path line originalLine
        comments(first: 100) { nodes { body url author { login __typename } } } } } } } }"""
REPLY = """mutation($thread: ID!, $body: String!) {
  addPullRequestReviewThreadReply(input: {pullRequestReviewThreadId: $thread, body: $body}) { clientMutationId } }"""
RESOLVE = """mutation($thread: ID!) { resolveReviewThread(input: {threadId: $thread}) { clientMutationId } }"""
UNRESOLVE = """mutation($thread: ID!) { unresolveReviewThread(input: {threadId: $thread}) { clientMutationId } }"""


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


def by_bot(comment):
    author = comment.get("author") or {}
    return author.get("__typename") == "Bot" or is_bot({"login": author.get("login", "")})


def thread_item(thread):
    """(kind, ID) of a thread the Implement workflow opened for an item to settle, or None."""
    match = ITEM.match(thread["comments"]["nodes"][0]["body"] or "")
    return (match.group(1), match.group(2)) if match else None


def bot_said(thread, text):
    return any(by_bot(c) and text in (c["body"] or "") for c in thread["comments"]["nodes"][1:])


def item_command(thread, kind):
    """((command, argument), comment) of the latest reply people wrote with an item command, or (None, None).
    The command is "" when the reply used a command the item does not accept (the argument names it)."""
    for comment in reversed(thread["comments"]["nodes"][1:]):
        if not by_bot(comment) and (found := items.parse(kind, comment["body"])):
            return found, comment
    return None, None


def where(thread):
    comment = thread["comments"]["nodes"][0]
    line = thread.get("line") or thread.get("originalLine")
    return f"review comment on `{thread['path']}`" + (f" line {line}" if line else "") + f": {comment['url']}"


def describe(thread):
    """A task description for a review thread: its first comment's prose and where it points."""
    comment = thread["comments"]["nodes"][0]
    return f"{comment_text(re.sub(r'<!--.*?-->', '', comment['body'] or '', flags=re.DOTALL))} ({where(thread)})"


def problem(kind, found):
    """Why a resolved item thread cannot be applied, or "" when its command can."""
    accepted = ", ".join(f"`{c}`" for c in items.COMMANDS[kind])
    if not found:
        return f"it was resolved without a command, so nothing was applied. Reply with one of {accepted} and resolve it."
    command, argument = found
    if not command:
        return f"`{argument}` does not settle a {kind}. Reply with one of {accepted} and resolve it."
    if not argument.split("\n")[0].strip():
        return f"`{command}` needs its text on the command line. Reply again and resolve it."
    return ""


def plan(github, number, review, state):
    """What the review applies: (tasks [(description, thread or None)], answers [dict], reopen
    [(thread, reason)], pending [(thread, comment, command)]). Unresolved threads that are not item
    threads and the review's own text become tasks only on Request changes."""
    descriptions, answers, reopen, pending = [], [], [], []
    for thread in review_threads(github, number):
        item = thread_item(thread)
        if not item:
            if state == "changes_requested" and not thread["isResolved"] \
                    and comment_text(thread["comments"]["nodes"][0]["body"]):
                descriptions.append((describe(thread), thread))
            continue
        kind, item_id = item
        if bot_said(thread, APPLIED):
            continue
        found, comment = item_command(thread, kind)
        if not thread["isResolved"]:
            if found and found[0] and not bot_said(thread, PENDING.format(comment["url"])):
                pending.append((thread, comment, found[0]))
            continue
        reason = problem(kind, found)
        if reason:
            reopen.append((thread, reason))
            continue
        command, argument = found
        answer = {"kind": kind, "id": item_id, "command": command, "argument": argument, "thread": thread,
                  "task": None}
        if command == "/task":
            answer["task"] = len(descriptions)
            descriptions.append((f"{item_id}: {comment_text(argument)} ({where(thread)})", thread))
        answers.append(answer)
    text = comment_text(review.get("body"))
    if text and state == "changes_requested":
        descriptions.append((f"{text} (review: {review['html_url']})", None))
    return descriptions, answers, reopen, pending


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


def record_check(text, item_id, result, evidence):
    """ledger.md with the `needs human verification` row of `item_id` set to `result` and `evidence`."""
    lines = text.split("\n")
    for index, line in enumerate(lines):
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if line.lstrip().startswith("|") and len(cells) >= 4 and cells[0] == item_id \
                and cells[1] == "needs human verification":
            lines[index] = f"| {item_id} | {result} | {cell(evidence)} | {cells[3]} |"
    return "\n".join(lines)


def answer_text(answer, ids):
    """What a decision records as its answer, or a check as its evidence; None when nothing is recorded."""
    command, argument = answer["command"], answer["argument"]
    if command == "/task":
        if answer["kind"] == "check":
            return None
        text = f"{comment_text(argument).rstrip('.')}. Became {ids[answer['task']]}"
    elif command == "/issue":
        text = f"Follow-up spec #{answer['issue']}: {argument.split(chr(10))[0].strip()}"
    else:
        text = comment_text(argument)
    return f"{cell(text).rstrip('.')}."


def record(spec_dir, answers, ids, author):
    """Write each answer into learnings.md or ledger.md."""
    for answer in answers:
        text = answer_text(answer, ids)
        path = spec_dir / FILES[answer["kind"]]
        if text is None or not path.exists():
            continue
        text += f" (@{author}: {answer['thread']['comments']['nodes'][0]['url']})"
        content = path.read_text(encoding="utf-8")
        if answer["kind"] == "decision":
            content = record_decision(content, answer["id"], text)
        else:
            content = record_check(content, answer["id"], items.RESULTS[answer["command"]], text)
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
        recorded = [f"- {a['id']}: {a['command']}" for a in answers if a["command"] != "/task"]
        if ids:
            message = (f"Review fixes: append {ids[0]} to {ids[-1]} from @{author}\n\n"
                       + "\n".join(f"- {i} {d}" for i, d in zip(ids, descriptions)))
            if recorded:
                message += "\n\nRecorded answers:\n" + "\n".join(recorded)
        else:
            message = f"Review answers: record {len(recorded)} from @{author}\n\n" + "\n".join(recorded)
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
                   "**Approve** to decline the remaining findings. The threads of open spec decisions and "
                   "human checks each recommend a command: reply with one and resolve the thread; your review "
                   "applies them, whatever its verdict.")


def create_issues(github, spec, answers, log):
    for answer in answers:
        if answer["command"] == "/issue":
            title, _, body = answer["argument"].partition("\n")
            title = " ".join(title.split())
            body = (body.strip("\n").rstrip() + f"\n\nFollow-up of {answer['id']} in `specs/{spec}`: "
                    f"{answer['thread']['comments']['nodes'][0]['url']}").strip()
            answer["issue"], created = github.open_issue(title, body)
            log(f"{'Created' if created else 'Reused'} #{answer['issue']} for {answer['id']}.")


def applied_reply(spec, answer, ids):
    if answer["command"] == "/task":
        return f"Added as {ids[answer['task']]} in `specs/{spec}/tasks.md`."
    where_ = f"`specs/{spec}/{FILES[answer['kind']]}`"
    if answer["command"] == "/issue":
        return f"Created #{answer['issue']} for the follow-up spec and recorded it as the answer in {where_}."
    if answer["kind"] == "check":
        return f"Recorded as `{items.RESULTS[answer['command']]}` in {where_}."
    return f"Recorded the answer in {where_}."


def reply(github, thread, body):
    github.graphql(REPLY, {"thread": thread["id"], "body": body})


def handoff_settled(github, pull, spec, log):
    """For a pull request handed over to settle its items: start the code review once none is left in the
    checked-out spec; otherwise say which are left."""
    decisions, checks = items.unsettled(spec)
    if decisions or checks:
        left = [item_id for item_id, _ in decisions + checks]
        log(f"Still to settle: {', '.join(left)}.")
        return f" Still to settle before the code review: {', '.join(left)}."
    items.mark_implemented(spec, pull["head"]["ref"])
    why = "Every open spec decision and human check is settled."
    github.upsert_comment(pull["number"], items.handoff_marker(spec), f"### {items.HANDOFF_HEADING}\n\n{why} "
                          "This pull request is ready for review; Copilot reviews the code first.")
    issue = github.spec_issues().get(spec)
    items.start_code_review(github, pull, issue["number"] if issue else pull["number"], why, log)
    log("Every item is settled: marked the spec Implemented and the pull request ready for review.")
    return " Every item is settled: the spec is Implemented, this pull request is ready for review and Copilot reviews the code."


def process(github, pull, spec, review, state, log, commit=commit_review, handoff=False):
    number, author = pull["number"], review["user"]["login"]
    descriptions, answers, reopen, pending = plan(github, number, review, state)
    for thread, reason in reopen:
        github.graphql(UNRESOLVE, {"thread": thread["id"]})
        reply(github, thread, f"Reopened: {reason}")
    for thread, comment, command in pending:
        reply(github, thread, f"{PENDING.format(comment['url'])}`{command}` is not applied yet: resolve this "
                              "thread, then submit a review to apply it.")
    if not descriptions and not answers:
        if state == "changes_requested" and not reopen:
            github.comment(number, f"@{author} requested changes, but no review thread is unresolved and the "
                                   "review has no text, so there is nothing to implement. Leave review comments, "
                                   "or write what to change in the review, and request changes again.")
        log(f"Review by @{author}: nothing to apply; reopened {len(reopen)}, waiting {len(pending)}.")
        if handoff and not any(items.unsettled(spec)):
            github.comment(number, handoff_settled(github, pull, spec, log).strip())
        return None
    create_issues(github, spec, answers, log)
    ids, reopened = commit(pull["head"]["ref"], spec, author, [d for d, _ in descriptions], answers)
    if descriptions and not ids:
        github.comment(number, f"`specs/{spec}/tasks.md` does not exist on this branch; nothing was applied.")
        return log("No tasks.md on the branch.")
    for answer in answers:
        reply(github, answer["thread"], f"{APPLIED}{applied_reply(spec, answer, ids)}")
    for task_id, (_, thread) in zip(ids, descriptions):
        if thread and not thread_item(thread):
            reply(github, thread, f"Added as {task_id} in `specs/{spec}/tasks.md`.")
            github.graphql(RESOLVE, {"thread": thread["id"]})
    settled = [a["id"] for a in answers]
    note = f"Applied @{author}'s review"
    if settled:
        note += f": settled {', '.join(settled)}"
    if not ids:
        extra = handoff_settled(github, pull, spec, log) if handoff else ""
        github.comment(number, f"{note}. No task was added.{extra}")
        return log(f"Settled {', '.join(settled)} from the review of @{author}.")
    note += (f"{' and' if settled else ':'} added {', '.join(ids)} to `specs/{spec}/tasks.md` as one phase"
             + (" and set the spec back to Ready" if reopened else "")
             + ("" if pull.get("draft") else "; this pull request is a draft again") + ".")
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    if handoff:
        github.remove_label(number, HANDOFF_LABEL)
    issue = github.spec_issues().get(spec)
    labels = label_names(issue) if issue else []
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
    if pull.get("draft") and HANDOFF_LABEL not in label_names(pull):
        return log("The pull request is a draft: implementation is running, so the review is ignored.")
    handoff = bool(pull.get("draft"))
    spec, user = branch[len("specs/"):], review["user"]
    if user["login"] in COPILOT_LOGINS:
        if handoff:
            return log("Copilot reviews once the open spec decisions and human checks are settled; ignored.")
        return copilot_reviewed(github, pull, spec, log)
    state = (review.get("state") or "").lower()
    if is_bot(user) or state not in ("changes_requested", "approved", "commented"):
        return log(f"Review by `{user['login']}` ({review.get('state')}) needs no action.")
    permission = github.get(f"collaborators/{user['login']}/permission").get("permission")
    if permission not in WRITERS:
        return log(f"@{user['login']} has `{permission}` access; review answers and tasks need write access. "
                   "Ignored.")
    return process(github, pull, spec, review, state, log, commit, handoff)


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
