"""Drive one step of GitHub implementation for a spec on its `specs/<spec-id>` branch.

Implementation only works on a draft pull request: the review step makes it ready for review once no
open spec decision or human check is left to settle (the Review workflow does when the reviewer settles
the last one), and review tasks (a review that requests changes) or `/retry` turn it back into a draft.

  implement.py decide   First merge the default branch into the spec branch: push a clean merge, or
                        choose `merge` so the agent resolves its conflicts. Then choose the step:
                        `task` (next open task), `converge`, `test`, `review` (the branch is still at
                        the commit the last passing test built, input TESTED), `stop`, or `skip` when
                        the issue is no longer implementing, its pull request is not a draft, or it
                        was closed without merging, which cancels implementation.
                        Writes `action`, `spec`, `pull_request`, `open`, `phase`, `sha` (the commit a
                        `test` step builds or a `review` step marks ready) and `reason` to
                        GITHUB_OUTPUT. For `task` it posts the phase's comment on the pull request.
  implement.py review   Open one review thread per item the reviewer must still decide (open spec
                        decisions in learnings.md) or check (`needs human verification` rows in
                        ledger.md), also listed in one comment. While any is left, the pull request
                        stays a draft with the `speckit:handoff` label and the Review workflow starts
                        the code review once the reviewer settled them all. Otherwise mark the spec
                        Implemented, the pull request ready for review and request Copilot. Fails when
                        the branch moved since the tested commit (TESTED_SHA).
  implement.py finish   Act on the step's result: dispatch the next run or stop with
                        `speckit:status:failed`. After a failed test it acts on the analysis: a phase
                        of fix tasks is implemented and converged again before the next test, and an
                        environment failure repeats the test. A passed test dispatches the review
                        step while the branch is still at the tested commit; otherwise it tests again.
                        After a `task` it updates the phase's comment: done with the agent's summary,
                        or stopped.

The pull request is the implementation log: each task is one commit, and each attempt at a phase has
one comment, posted when the attempt starts so GitHub shows its commits underneath it. A phase that
stops and is retried with /retry gets a new comment, so the log shows every attempt.

Each workflow and script runs from the default branch; spec files are checked out from `BRANCH`.
Each run does one step and dispatches the next run on the default branch. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_REF_NAME, DEFAULT_BRANCH, BRANCH,
GITHUB_RUN_ID, GITHUB_SERVER_URL, GITHUB_OUTPUT, and the workflow inputs ISSUE, CONVERGED,
FIX_ROUND, PROOF_ROUND, TESTED and NOTE (the `/retry` note, carried until a task phase is done).
`decide` reads SYNC_TOKEN (`app` when the checkout uses the Spec Kit app token, which can push
workflow files; `failed` when the app is configured but its token could not be created) and
BRANCH_CHECKOUT (the outcome of checking out the spec branch). `finish` also reads ACTION, OPEN,
PHASE, AGENT_RESULT, AGENT_OUTCOME, AGENT_REASON, AGENT_RETRY, AGENT_ISSUE, PUSHED, TEST_RESULT,
TESTED_SHA, REVIEW_RESULT, ANALYZE_RESULT, ANALYZE_OUTCOME, ANALYZE_REASON, ANALYZE_RETRY,
ANALYZE_ISSUE and ANALYZE_PUSHED.
A stop comment recommends one `/retry`: with the agent's suggested note (AGENT_RETRY,
ANALYZE_RETRY) when it has one, preceded by a pre-filled tracking-issue link when the note needs
an issue (AGENT_ISSUE, ANALYZE_ISSUE), otherwise a plain `/retry` after fixing the cause. A stop
emits a warning annotation and links its comment at the top of the run summary. The agent
branches call agent.yml.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
import tasks  # noqa: E402
import items  # noqa: E402
from github import (COPILOT_REVIEWER, HANDOFF_LABEL, ITEM, MARKER, STATUS_PREFIX, assignees,  # noqa: E402
                    cancelled, command_block, from_env, label_names, normalized, summary)

WORKFLOW = "implement.yml"
MAX_FIX_ROUNDS = 3
MAX_PROOF_ROUNDS = 2
IMPLEMENTING, FAILED = STATUS_PREFIX + "implementing", STATUS_PREFIX + "failed"
WORKFLOWS = ".github/workflows/"
BOT_NAME = "github-actions[bot]"
BOT_EMAIL = "41898282+github-actions[bot]@users.noreply.github.com"
APP_TOKEN_SETUP = ("Set the `SPECKIT_APP_ID` variable and `SPECKIT_APP_PRIVATE_KEY` secret of a GitHub App "
                   "with Contents and Workflows write access to merge them automatically.")
APP_TOKEN_FAILED = ("The Spec Kit app token could not be created, so the run fell back to the workflow token: "
                    "check that `SPECKIT_APP_PRIVATE_KEY` belongs to app `SPECKIT_APP_ID` and that the app is "
                    "installed on this repository with Contents and Workflows write access. The run's "
                    "`Create the Spec Kit app token` step shows the error.")


def env(name, default=""):
    return os.environ.get(name, default) or default


def run_url(repository):
    return f"{env('GITHUB_SERVER_URL', 'https://github.com')}/{repository}/actions/runs/{env('GITHUB_RUN_ID')}"


def phase_marker(spec, number):
    """Identifies the comment of one attempt at a phase: a retried phase gets a new comment."""
    return f"<!-- speckit-phase: {spec} {number} run {env('GITHUB_RUN_ID')} -->"


def tasks_url(repository, branch, spec, title):
    """Link to a phase heading in the spec's tasks.md, with GitHub's heading anchor."""
    anchor = re.sub(r"[^\w\- ]", "", title.strip().lower()).replace(" ", "-")
    return f"{env('GITHUB_SERVER_URL', 'https://github.com')}/{repository}/blob/{branch}/specs/{spec}/tasks.md#{anchor}"


def run_title(title):
    """A phase heading as the next run's title: `Phase 3: User Story 1 - Operator Brings a Club Stamp
    Online Safely`, without its priority and markers."""
    title = re.sub(r"\s*\(Priority:[^)]*\).*$", "", title.strip())
    return shorten(re.sub(r"[^\w\s:.,'()&/+-]", "", title).strip(), 100)


def shorten(text, limit=160):
    return text if len(text) <= limit else text[:limit - 1].rstrip() + "\u2026"


def phase_comment(phase, state, url, text="", link=""):
    """The pull request comment of a phase: `running`, `done` with the agent's summary (or partly done
    when tasks of the phase remain for the next run), or `stopped` with the reason."""
    _, title, items = phase
    ids = [task_id for task_id, _, _ in items]
    span = ids[0] if len(ids) == 1 else f"{ids[0]}\u2013{ids[-1]}"
    count = f"{len(ids)} task{'' if len(ids) == 1 else 's'} ({span})"
    done = sum(1 for _, checked, _ in items if checked)
    if state == "done" and done < len(ids):
        state, status = "partial", f"{done} of {count} done; the next run continues this phase."
    icon, status = {
        "running": ("\U0001F504", f"Implementing {count}, one commit per task underneath."),
        "done": ("\u2705", f"{count} done."),
        "partial": ("\u23F8\uFE0F", status if state == "partial" else ""),
    }.get(state, ("\u26D4", f"Stopped with {done} of {count} done."))
    lines = [f"### {icon} [{title}]({link})" if link else f"### {icon} {title}", ""]
    if text:
        lines += [*(f"> {line}" if line else ">" for line in text.splitlines()), ""]
    lines += [f"{status} [Run]({url})", "", "<details><summary>Tasks</summary>", ""]
    lines += [f"- [{'x' if checked else ' '}] {task_id} {shorten(description)}" for task_id, checked, description in items]
    return "\n".join(lines + ["", "</details>"])


def output(**values):
    path = os.environ.get("GITHUB_OUTPUT")
    for key, value in values.items():
        print(f"{key}={value}")
        if path:
            with open(path, "a", encoding="utf-8") as handle:
                handle.write(f"{key}={value}\n")


def tasks_text(spec):
    path = Path("specs") / spec / "tasks.md"
    return path.read_text(encoding="utf-8") if path.exists() else ""


def validate_target():
    default_branch = env("DEFAULT_BRANCH", "main")
    workflow_branch = env("GITHUB_REF_NAME")
    branch = env("BRANCH")
    if workflow_branch != default_branch:
        raise ValueError(f"Workflow must run from `{default_branch}`, not `{workflow_branch}`.")
    if not branch.startswith("specs/") or branch.count("/") != 1 or not branch[len("specs/"):]:
        raise ValueError(f"`{branch}` is not a valid spec branch.")


def decide_action(open_ids, converged, tested=False):
    """Return (action, reason) for a branch state. `tested`: Build passed on the current commit."""
    if open_ids:
        return "task", open_ids[0]
    if not converged:
        return "converge", "converge"
    if tested:
        return "review", "review"
    return "test", "build"


def git(*args, check=True):
    return subprocess.run(["git", *args], check=check, capture_output=True, text=True,
                          encoding="utf-8", errors="replace")


def manual_merge(branch, default_branch, why):
    return (f"{why} Merge it yourself:\n\n```bash\ngit fetch origin\ngit switch {branch}\n"
            f"git pull --ff-only\ngit merge origin/{default_branch}\ngit push\n```")


def sync_default_branch(branch, spec, default_branch, can_push_workflows=False, app_token_failed=False):
    """Merge the default branch into the checked-out spec branch so the pull request stays mergeable.

    Returns (state, detail): `current` when the branch already contains it, `merged` after pushing
    a clean merge, `conflict` with the conflicted paths for the agent to resolve, or `blocked` with
    the reason a human must merge. GITHUB_TOKEN cannot push workflow changes, so without the
    Spec Kit app token (`can_push_workflows`) a default branch that changed `.github/workflows/`
    since the branches diverged is `blocked`; `app_token_failed` says the app is configured but its
    token could not be created.
    """
    git("fetch", "--quiet", "origin", default_branch)
    upstream = f"origin/{default_branch}"
    if git("merge-base", "--is-ancestor", upstream, "HEAD", check=False).returncode == 0:
        return "current", ""
    workflows = [] if can_push_workflows else [
        path for path in git("diff", "--name-only", f"HEAD...{upstream}", "--", WORKFLOWS).stdout.splitlines() if path]
    if workflows:
        return "blocked", manual_merge(branch, default_branch, (
            f"`{default_branch}` changed workflow files since `{branch}` branched off "
            f"({', '.join(f'`{path}`' for path in workflows[:5])}"
            f"{', ...' if len(workflows) > 5 else ''}), and the workflow token cannot push them. "
            + (APP_TOKEN_FAILED if app_token_failed else APP_TOKEN_SETUP)))
    git("config", "user.name", BOT_NAME)
    git("config", "user.email", BOT_EMAIL)
    merge = git("merge", "--no-ff", "--no-edit", "-m", f"Merge {default_branch} into {branch}",
                "-m", f"Spec: {spec}", upstream, check=False)
    if merge.returncode != 0:
        conflicts = [path for path in git("diff", "--name-only", "--diff-filter=U").stdout.splitlines() if path]
        git("merge", "--abort", check=False)
        if conflicts:
            return "conflict", conflicts
        return "blocked", manual_merge(branch, default_branch,
                                       f"Merging `{default_branch}` failed: {merge.stderr.strip()}")
    push = git("push", "origin", f"HEAD:{branch}", check=False)
    if push.returncode != 0:
        git("reset", "--hard", "HEAD^1")
        return "blocked", manual_merge(branch, default_branch,
                                       f"Pushing the merge of `{default_branch}` failed: {push.stderr.strip()}")
    return "merged", ""


def decide():
    validate_target()
    github = from_env(agent="speckit-implement")
    branch, issue_number = env("BRANCH"), env("ISSUE")
    spec = branch[len("specs/"):]
    issue = github.get(f"issues/{issue_number}")
    marker = MARKER.search(issue.get("body") or "")
    latest = github.latest_pull(branch) if spec else None
    pull = latest if latest and latest.get("state") == "open" else None
    reason, action = None, "stop"
    if not spec or not marker or marker.group(1) != spec:
        reason = f"Branch `{branch}` does not belong to the spec of issue #{issue_number}."
    elif cancelled(latest):
        reason, action = f"#{latest['number']} was closed without merging; implementation was cancelled.", "skip"
    elif IMPLEMENTING not in label_names(issue):
        reason, action = f"Issue #{issue_number} is not `{IMPLEMENTING}`; nothing to do.", "skip"
    elif pull is None:
        reason = f"No open pull request exists for `{branch}`."
    elif not pull.get("draft"):
        reason, action = (f"#{pull['number']} is ready for review; implementation only works on draft pull "
                          "requests. Requesting changes in a review or `/retry` turns it back into a draft."), "skip"
    elif env("BRANCH_CHECKOUT", "success") != "success":
        reason = f"Branch `{branch}` could not be checked out; it may have been deleted."
    if not reason:
        default_branch = env("DEFAULT_BRANCH", "main")
        state, detail = sync_default_branch(branch, spec, default_branch, env("SYNC_TOKEN") == "app",
                                            env("SYNC_TOKEN") == "failed")
        if state == "merged":
            print(f"Merged `{default_branch}` into `{branch}`.")
        elif state == "conflict":
            action, reason = "merge", f"merge {default_branch}"
            print(f"Merging `{default_branch}` conflicts in: {', '.join(detail)}")
        elif state == "blocked":
            reason = detail
    open_ids = tasks.open_tasks(tasks_text(spec)) if spec else []
    head = git("rev-parse", "HEAD", check=False).stdout.strip() if not reason else ""
    if not reason:
        # Review only while the branch is still at the commit the last passing Build tested; merging the
        # default branch or any other push since then leads to another test.
        tested = bool(head) and env("TESTED") == head
        action, reason = decide_action(open_ids, env("CONVERGED") == "true", tested)
    phase = tasks.current_phase(tasks_text(spec)) if action == "task" else None
    # The commit the test step builds, or the tested commit the review step marks ready.
    sha = head if action in ("test", "review") else ""
    if phase and pull:
        try:
            github.upsert_comment(pull["number"], phase_marker(spec, phase[0]),
                                  phase_comment(phase, "running", run_url(github.repository), "",
                                                tasks_url(github.repository, env("BRANCH"), spec, phase[1])))
        except RuntimeError as error:
            print(f"::warning::Could not post the phase comment: {error}")
    output(action=action, spec=spec, pull_request=(pull or {}).get("number", ""), open=len(open_ids),
           phase=phase[0] if phase else "", sha=sha, reason=json.dumps(reason))
    summary(f"Implement: {action}", [reason])
    return 0


class Run:
    def __init__(self, github):
        self.github = github
        self.issue, self.branch = int(env("ISSUE")), env("BRANCH")
        self.default_branch = env("DEFAULT_BRANCH", "main")
        self.spec = self.branch[len("specs/"):]
        self.pull = int(env("PULL_REQUEST") or 0)
        self.url = run_url(github.repository)
        self.inputs = {"issue": self.issue, "branch": self.branch, "converged": env("CONVERGED", "false"),
                       "fix_round": int(env("FIX_ROUND", "0")),
                       "proof_round": int(env("PROOF_ROUND", "0")),
                       "note": env("NOTE")}
        self.lines = []

    def log(self, message):
        print(message)
        self.lines.append(message)

    def next(self, reason="", **changes):
        # `tested` only carries a passing Build's commit to the run right after it.
        inputs = {**self.inputs, "tested": "", **changes}
        text = tasks_text(self.spec)
        open_ids = tasks.open_tasks(text)
        # A spec with open tasks, or whose tasks this run implemented, is not converged by definition.
        if open_ids or env("ACTION") == "task":
            inputs["converged"] = "false"
        # A `/retry` note settles the work that stopped; once a task phase is done it has served.
        if env("ACTION") == "task":
            inputs["note"] = ""
        action, planned = decide_action(open_ids, inputs["converged"] == "true", bool(inputs["tested"]))
        phase = tasks.current_phase(text) if action == "task" else None
        # A run that implements tasks is always titled with its phase, whatever reason the caller gives.
        if phase:
            inputs["reason"] = run_title(phase[1])
        else:
            inputs["reason"] = "stop" if action == "stop" else reason or planned
        self.github.dispatch(WORKFLOW, self.default_branch, inputs)
        self.log(f"Dispatched the next run: {inputs['reason']}.")

    def report_phase(self, state, text=""):
        """Update the comment that decide posted in this run when the phase started."""
        number = env("PHASE")
        phase = next((p for p in tasks.phases(tasks_text(self.spec)) if str(p[0]) == number), None)
        if not (self.pull and phase and phase[2]):
            return
        try:
            self.github.upsert_comment(self.pull, phase_marker(self.spec, number),
                                       phase_comment(phase, state, self.url, text,
                                                     tasks_url(self.github.repository, self.branch, self.spec, phase[1])))
        except RuntimeError as error:
            self.log(f"Could not update the phase comment: {error}")

    def fail(self, reason, retry="", issue=None):
        issue_data = self.github.get(f"issues/{self.issue}")
        labels = [l for l in label_names(issue_data) if not l.startswith(STATUS_PREFIX)] + [FAILED]
        self.github.set_labels(self.issue, labels)
        message = stop_comment(reason, self.url, self.branch, retry, issue)
        link = self.github.comment(self.issue, message)
        if self.pull:
            link = self.github.comment(self.pull, message) or link
        first = reason.strip().splitlines()[0] if reason.strip() else "Implementation stopped."
        where = f" Next steps: {link}" if link else ""
        # A stopped implementation is a handled outcome, so the run stays green; the annotation and
        # the summary's first line make it visible on the run page.
        print(f"::warning title=Implementation stopped::{first}{where}")
        self.lines.insert(0, f"**Implementation stopped.** "
                             + (f"[What to do next]({link})" if link else "See the pull request's last comment."))
        self.log(f"Stopped with `{FAILED}`: {reason}")

    def request_reviews(self):
        """Request only Copilot; the Review workflow requests the assignees once Copilot has reviewed."""
        return items.request_copilot(self.github, self.pull, self.log)

    def complete(self):
        """Open the item threads first. While an open spec decision or human check is left, the pull
        request stays a draft with the handoff label and the Review workflow starts the code review once
        the reviewer settled them all; otherwise the code review starts now."""
        threads = post_item_review(self.github, self.pull, self.spec, self.log)
        deciders = assignees(self.github.get(f"issues/{self.issue}")) if threads else []
        handoff = handoff_comment(self.github.repository, self.branch, self.spec, threads, deciders)
        if handoff:
            self.github.upsert_comment(self.pull, items.handoff_marker(self.spec), handoff)
        done = f"Every task is done, converge found no gaps and Build passed ({self.url})."
        if threads:
            self.github.add_label(self.pull, HANDOFF_LABEL)
            self.github.comment(self.issue, f"{done} Before the code review starts, settle the {threads} open spec "
                                            f"decision(s) and human check(s) in their review threads on #{self.pull}. "
                                            "The pull request stays a draft until none is left; then the spec is "
                                            "marked Implemented, the pull request becomes ready for review and "
                                            "Copilot is requested.")
            self.log(f"Waiting for the reviewer to settle {threads} item(s) before the code review.")
            return
        items.mark_implemented(self.spec, self.branch)
        pull = self.github.get(f"pulls/{self.pull}")
        items.start_code_review(self.github, pull, self.issue, done, self.log)
        self.log("Marked the spec Implemented and the pull request ready for review.")


ISSUE_PLACEHOLDER = re.compile(r"#<[^<>]+>")
# A body line that starts with a command would split the comment's commands.
COMMAND_START = re.compile(r"^([ \t]*)/(issue|retry)\b", re.IGNORECASE | re.MULTILINE)


def issue_steps(issue, retry):
    """Commands that create the tracking issue a suggested note refers to with `#<...>`, then continue.
    The `/issue` command carries the whole issue: its title on the command line, its body below."""
    body = COMMAND_START.sub(r"\1\\/\2", issue["body"])
    return ("**Recommended:** comment this on the pull request. It holds two commands, separated by a "
            "blank line:\n\n"
            "1. `/issue <title>` creates the tracking issue; the lines below the title are its body. "
            "Review or edit both before posting: the issue's `## Spec input` section is the input "
            "for a later `/speckit-specify #<number>`.\n"
            "2. `/retry <note>` continues with your note as your decision for the stopped work, with "
            "`#<issue>` replaced by the new issue's number.\n\n"
            + command_block(f"/issue {issue['title']}\n{body}\n\n/retry {retry}"))


def stop_comment(reason, url, branch, retry="", issue=None):
    """The comment of a stopped implementation: one recommended `/retry` to continue, with the others
    collapsed. `retry` is the note the agent suggests; without one, fixing the cause comes first.
    `issue` ({title, body}) adds an `/issue` command first when the note needs the issue's number."""
    head = f"Implement stopped: {reason}\n\nRun: {url}\n\n"
    fix = f"Fix the cause yourself on `{branch}`, then continue with a plain `/retry`."
    decide = ("Decide how the agent should finish the stopped work, then continue with "
              "`/retry <your decision>`; the next attempt follows your note.")
    if retry:
        others = f"\n\n<details><summary>Other ways to continue</summary>\n\n- {decide}\n- {fix}\n\n</details>"
        if issue and ISSUE_PLACEHOLDER.search(retry):
            return head + issue_steps(issue, retry) + others
        placeholder = (" Replace each `<...>` placeholder first, for example with the number of an "
                       "issue you create." if re.search(r"<[^<>]+>", retry) else "")
        return (head + "**Recommended:** comment this on the pull request. The next attempt follows "
                "your note as your decision for the stopped work." + placeholder + "\n\n"
                + command_block(f"/retry {retry}") + others)
    return (head + f"**Recommended:** {fix}\n\n" + command_block("/retry")
            + f"\n\n<details><summary>Other ways to continue</summary>\n\n- {decide}\n\n</details>")


ITEM_REVIEW = """**Decisions before code review:** you are not reviewing code yet. Reply in each thread below with \
a command (each recommends one), resolve the thread, then submit a **Comment** review: nothing is applied until you \
submit, then every resolved thread with a command is applied in one commit. The command says how the item is \
settled, resolving says you are done with it.

- Decisions: `/answer <text>` records your answer in `learnings.md`, `/task <change>` appends a Review fixes \
task, `/issue <title>` with a `## Spec input` body creates a follow-up spec issue.
- Checks: `/confirm <evidence>` or `/defer <reason>` records the result in `ledger.md`, `/task <change>` appends \
a Review fixes task.

A resolved thread without a command is reopened; a command in an unresolved thread waits until you resolve it. \
No command edits `spec.md`, the plan artifacts or an existing task, so none makes the spec stale: a change to what \
the spec states goes into a follow-up spec through `/issue`. Once no item is left, the pull request becomes ready \
for review and Copilot reviews the code; a `/task` first continues implementation."""


def decision_entries(learnings):
    """(line number, ID, title, entry lines) of each unanswered open spec decision in learnings.md."""
    open_ids = {heading for heading, _ in items.open_decisions(learnings)}
    lines, inside, found = learnings.splitlines(), False, []
    for number, line in enumerate(lines, 1):
        if line.startswith("## "):
            inside = line.strip() == "## Open spec decisions"
        match = re.match(r"### (OD\d+):\s*(.+)", line) if inside else None
        if match and match.group(1) in open_ids:
            open_ids.discard(match.group(1))
            entry = []
            for following in lines[number:]:
                if following.startswith("#"):
                    break
                entry.append(following)
            found.append((number, match.group(1), match.group(2).strip(), entry))
    return found


def item_threads(spec):
    """One inline review comment ({path, line, side, body}) per open spec decision and per
    `needs human verification` ledger row, on its heading or row, with its recommended command."""
    folder = Path("specs") / spec
    read = lambda name: (folder / name).read_text(encoding="utf-8") if (folder / name).exists() else ""
    comments, ledger = [], read("ledger.md")
    for number, item_id, title, entry in decision_entries(read("learnings.md")):
        written = next((m.group(1) for line in entry if line.lstrip().startswith("- **Recommended**")
                        and (m := items.RECOMMENDED.search(line))), "")
        details = "\n".join(l for l in entry if not l.lstrip().startswith("- **Recommended**")).strip()
        body = items.thread_body("decision", item_id, f"**{item_id}: {title}**", details,
                                 items.recommend("decision", written))
        comments.append({"path": f"{folder.as_posix()}/learnings.md", "line": number, "side": "RIGHT",
                         "body": body})
    written = items.check_recommendations(ledger)
    for number, line in enumerate(ledger.splitlines(), 1):
        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        if line.lstrip().startswith("|") and len(cells) >= 3 and cells[1] == "needs human verification":
            body = items.thread_body("check", cells[0], f"**{cells[0]}** needs human verification: {cells[2]}",
                                     "", items.recommend("check", written.get(cells[0], ""), cells[2]))
            comments.append({"path": f"{folder.as_posix()}/ledger.md", "line": number, "side": "RIGHT",
                             "body": body})
    return comments


def post_item_review(github, pull, spec, log=print):
    """Open one review thread per item that has none yet, all in one review, and bring the first comment
    of the existing ones up to date. Returns how many items have a thread; 0 when there are none or the
    review could not be posted."""
    comments = item_threads(spec)
    if not comments:
        return 0
    posted = {match.group(0): item for item in github.paginate(f"pulls/{pull}/comments?per_page=100")
              if not item.get("in_reply_to_id") and (match := ITEM.match(item.get("body") or ""))}
    new = []
    for comment in comments:
        existing = posted.get(ITEM.match(comment["body"]).group(0))
        if not existing:
            new.append(comment)
        elif normalized(existing.get("body")) != normalized(comment["body"]):
            try:
                github.request("PATCH", f"pulls/comments/{existing['id']}", {"body": comment["body"]})
                log(f"Updated the review thread of {ITEM.match(comment['body']).group(2)}.")
            except RuntimeError as error:
                log(f"Could not update the review thread of {ITEM.match(comment['body']).group(2)}: {error}")
    if new:
        try:
            github.request("POST", f"pulls/{pull}/reviews", {"event": "COMMENT", "body": ITEM_REVIEW,
                                                              "comments": new})
        except RuntimeError as error:
            log(f"Could not open review threads for the items to settle: {error}")
            return 0
        log(f"Opened {len(new)} review thread(s) for the items to settle before the code review.")
    return len(comments)


def handoff_comment(repository, branch, spec, threads=0, deciders=()):
    """What the reviewer must decide or check before the code review (with item threads, mentioning the
    `deciders`) or before merging (without), or "" when nothing is left. `threads` is how many of the
    items have their own review thread."""
    folder = Path("specs") / spec
    read = lambda name: (folder / name).read_text(encoding="utf-8") if (folder / name).exists() else ""
    decisions, checks = items.open_decisions(read("learnings.md")), items.human_checks(read("ledger.md"))
    if not (decisions or checks):
        return ""
    base = f"{env('GITHUB_SERVER_URL', 'https://github.com')}/{repository}/blob/{branch}/specs/{spec}"
    lines = [f"### {items.HANDOFF_HEADING if threads else 'Before merging'}", ""]
    if threads:
        who = " ".join(f"@{login}" for login in deciders)
        lines += [(f"{who}: i" if who else "I") + "mplementation is done and needs your decisions before the code "
                  "review starts. You are not reviewing code yet: this pull request stays a draft until every "
                  "item below is settled, then it becomes ready for review and Copilot reviews the code.", "",
                  "**To settle an item:** reply in its review thread on `learnings.md` or `ledger.md` with a "
                  "command (each thread recommends one), resolve the thread, then submit a **Comment** review. "
                  "Nothing is applied until you submit; then every resolved thread with a command is applied in "
                  "one commit.", ""]
    if decisions:
        lines += [f"**Open spec decisions** ({len(decisions)}): the spec does not settle these, and the "
                  f"implementation follows one reading. Details in [learnings.md]({base}/learnings.md).", ""]
        lines += [f"- {heading}: {title}" for heading, title in decisions]
        if not threads:
            lines += ["", "Answer each in a review comment. An answer that refines the spec becomes a task when "
                      "you submit **Request changes**; one that changes what the spec states needs a follow-up "
                      "spec with a `## Supersedes` section; one that needs no change is recorded under the "
                      "decision as `- **Answer**: …`."]
        lines += [""]
    if checks:
        lines += [f"**Needs human verification** ({len(checks)}): converge could not check these on the runner. "
                  f"Details in [ledger.md]({base}/ledger.md).", ""]
        lines += [f"- {item_id}: {evidence}" for item_id, evidence in checks]
    return "\n".join(lines).rstrip()


def agent_issue(name):
    """The tracking issue an agent suggests, {title, body}, from a JSON object output, or None."""
    try:
        issue = json.loads(env(name) or "{}")
    except ValueError:
        return None
    if not isinstance(issue, dict) or not all(isinstance(issue.get(k), str) and issue[k].strip()
                                              for k in ("title", "body")):
        return None
    return {"title": issue["title"].strip(), "body": issue["body"].strip()}


def agent_reason(name):
    """The agent's reason from a JSON string output, or an empty string."""
    try:
        reason = json.loads(env(name) or '""')
    except ValueError:
        return ""
    return reason.strip() if isinstance(reason, str) else ""


def with_reason(message, reason, fallback):
    return f"{message}\n\n> {reason}" if reason else f"{message} {fallback}"


def agent_finished(result, outcome, pushed):
    """Whether an agent branch finished: it succeeded, or it pushed committed work and only a later
    step of its job (for example a post step) failed."""
    return result == "success" or (outcome == "committed" and bool(pushed))


def after_test(test_result, analyze_result, analyze_outcome, analyze_pushed, fix_round, proof_round,
               analyze_reason=""):
    """Return (step, input changes, reason) for the test branch: step is `complete`, `next` or `fail`.

    A failed test was analyzed unless the fix rounds were used up: `committed` added a phase of fix
    tasks, which converge checks again after they are done; `environment` asks for a proof run that
    repeats the tests on the same commit.
    """
    if test_result == "success":
        return ("complete", {}, "")
    if test_result != "failure":
        return ("fail", {}, f"Build did not finish (`{test_result or 'not run'}`).")
    if fix_round >= MAX_FIX_ROUNDS:
        return ("fail", {}, f"Build still fails after {MAX_FIX_ROUNDS} rounds of fix tasks.")
    if not agent_finished(analyze_result, analyze_outcome, analyze_pushed):
        return ("fail", {}, "Build failed and its analysis did not finish. The analysis run explains why.")
    if analyze_outcome == "committed" and analyze_pushed:
        return ("next", {"fix_round": fix_round + 1, "proof_round": 0}, "")
    if analyze_outcome == "environment":
        if proof_round >= MAX_PROOF_ROUNDS:
            return ("fail", {}, with_reason(
                f"Build failed for environment reasons {MAX_PROOF_ROUNDS + 1} times in a row.",
                analyze_reason, "The analysis in the run explains what failed."))
        return ("next", {"proof_round": proof_round + 1}, "proof run")
    return ("fail", {}, with_reason("Build failed and the analysis could not tell why.",
                                    analyze_reason, "Its summary in the run says what it found."))


def tested_head(sha):
    """Whether the checked-out spec branch is still at the commit Build tested."""
    return bool(sha) and git("rev-parse", "HEAD", check=False).stdout.strip() == sha


def finish():
    validate_target()
    run = Run(from_env(agent="speckit-implement"))
    action, before = env("ACTION"), int(env("OPEN", "0"))
    succeeded = agent_finished(env("AGENT_RESULT"), env("AGENT_OUTCOME"), env("PUSHED"))
    reason = agent_reason("AGENT_REASON")
    retry, issue = agent_reason("AGENT_RETRY"), agent_issue("AGENT_ISSUE")
    try:
        if action == "skip":
            run.log("Nothing to do.")
        elif action == "stop":
            run.fail(json.loads(env("REASON", '"Implementation cannot continue."')))
        elif action == "task":
            remaining = len(tasks.open_tasks(tasks_text(run.spec)))
            if not succeeded or not env("PUSHED") or remaining >= before:
                run.report_phase("stopped", reason)
                run.fail(with_reason("The agent did not complete the next task phase.", reason,
                                     "Its run explains what is missing."), retry, issue)
            else:
                run.report_phase("done", reason)
                run.next()
        elif action == "merge":
            if not succeeded or not env("PUSHED"):
                run.fail(manual_merge(run.branch, run.default_branch, with_reason(
                    f"The agent could not resolve the conflicts of merging `{run.default_branch}`.", reason,
                    "Its run explains why.") + "\n\n"), retry, issue)
            else:
                run.next()
        elif action == "converge":
            if not succeeded:
                run.fail(with_reason("Converge did not finish.", reason, "Its run explains why."), retry, issue)
            else:
                # A round that appended tasks leaves them open, and next() never treats open tasks as
                # converged. A round that only kept its records (learnings, ledger) appended none.
                run.next(converged="true")
        elif action == "test":
            step = after_test(env("TEST_RESULT"), env("ANALYZE_RESULT"), env("ANALYZE_OUTCOME"),
                              env("ANALYZE_PUSHED"), run.inputs["fix_round"], run.inputs["proof_round"],
                              agent_reason("ANALYZE_REASON"))
            if step[0] == "fail":
                run.fail(step[2], agent_reason("ANALYZE_RETRY"), agent_issue("ANALYZE_ISSUE"))
            elif step[0] == "next":
                run.next(reason=step[2], **step[1])
            elif tasks.open_tasks(tasks_text(run.spec)):
                run.next(proof_round=0)
            elif not tested_head(env("TESTED_SHA")):
                run.log(f"The branch moved after Build tested {env('TESTED_SHA')[:7] or 'its commit'}; testing again.")
                run.next(reason="retest", proof_round=0)
            else:
                run.next(reason="review", tested=env("TESTED_SHA"), proof_round=0)
        elif action == "review":
            if env("REVIEW_RESULT") == "success":
                run.log("Handed the pull request over for review.")
            else:
                run.fail("The review step did not finish (`" + (env("REVIEW_RESULT") or "not run")
                         + "`). Its run explains why.")
        else:
            run.fail(f"Unknown step `{action}`.")
    except (RuntimeError, subprocess.CalledProcessError) as error:
        run.fail(f"The workflow itself failed: {error}")
    summary("Implement", run.lines)
    return 0


def review():
    """The review step: Build passed on the commit decide resolved, so open the item threads and either wait
    for the reviewer to settle them or mark the spec Implemented, the pull request ready for review and
    request Copilot. Fails when the branch moved since that commit."""
    validate_target()
    run = Run(from_env(agent="speckit-implement"))
    tested = env("TESTED_SHA")
    if not tested_head(tested):
        print(f"error: `{run.branch}` is no longer at the tested commit {tested[:7] or '(none)'}.", file=sys.stderr)
        return 1
    run.complete()
    summary("Implement: review", run.lines)
    return 0


if __name__ == "__main__":
    command = sys.argv[1] if len(sys.argv) > 1 else ""
    if command not in ("validate", "decide", "review", "finish"):
        print(__doc__)
        sys.exit(2)
    if command == "validate":
        try:
            validate_target()
        except ValueError as error:
            print(f"error: {error}", file=sys.stderr)
            sys.exit(1)
        sys.exit(0)
    sys.exit({"decide": decide, "review": review, "finish": finish}[command]())
