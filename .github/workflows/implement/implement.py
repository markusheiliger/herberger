"""Drive one step of GitHub implementation for a spec on its `specs/<spec-id>` branch.

Implementation only works on a draft pull request: the review step makes it ready for review, and
review tasks (a review that requests changes) or `/retry` turn it back into a draft.

  implement.py decide   First merge the default branch into the spec branch: push a clean merge, or
                        choose `merge` so the agent resolves its conflicts. Then choose the step:
                        `task` (next open task), `converge`, `test`, `review` (the branch is still at
                        the commit the last passing test built, input TESTED), `stop`, or `skip` when
                        the issue is no longer implementing, its pull request is not a draft, or it
                        was closed without merging, which cancels implementation.
                        Writes `action`, `spec`, `pull_request`, `open`, `phase`, `sha` (the commit a
                        `test` step builds or a `review` step marks ready) and `reason` to
                        GITHUB_OUTPUT. For `task` it posts the phase's comment on the pull request.
  implement.py review   Mark the spec Implemented, the pull request ready for review and request
                        Copilot, and list on the pull request what the reviewer must still decide
                        (open spec decisions in learnings.md) or check (`needs human verification`
                        rows in ledger.md). Fails when the branch moved since the tested commit
                        (TESTED_SHA).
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
import urllib.parse
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
import tasks  # noqa: E402
from gitops import commit_and_push  # noqa: E402
from github import (COPILOT_REVIEWER, MARKER, STATUS_PREFIX, cancelled, command_block,  # noqa: E402
                    from_env, label_names, summary)

WORKFLOW = "implement.yml"
WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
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
        message = stop_comment(reason, self.url, self.branch, retry, issue, self.github.repository, self.pull)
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
        if self.github.request_reviews(self.pull, [COPILOT_REVIEWER], self.log):
            return "Copilot reviews it first; the assignees are asked to review once Copilot has reviewed."
        return ("Copilot could not be requested; request it from the pull request's Reviewers menu. The "
                "assignees are asked to review once Copilot has reviewed.")

    def complete(self):
        subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", f"specs/{self.spec}", "Implemented"],
                       check=True)
        if git("status", "--porcelain", "--untracked-files=no").stdout.strip():
            commit_and_push(self.branch, "Mark Implemented", spec=self.spec)
        pull = self.github.get(f"pulls/{self.pull}")
        if pull.get("draft"):
            self.github.set_draft(pull["node_id"], False)
        reviews = self.request_reviews()
        message = (f"Every task is done, converge found no gaps and Build passed ({self.url}). "
                   f"The pull request is ready for review. {reviews} It merges once an assignee approves "
                   "after Copilot's review. To add tasks, leave review comments and submit **Request "
                   "changes**: every unresolved review thread becomes a task.")
        self.github.comment(self.issue, message)
        handoff = handoff_comment(self.github.repository, self.branch, self.spec)
        if handoff:
            self.github.upsert_comment(self.pull, f"<!-- speckit-handoff: {self.spec} -->", handoff)
        self.log("Marked the spec Implemented and the pull request ready for review.")


MAX_ISSUE_URL = 8000
ISSUE_PLACEHOLDER = re.compile(r"#<[^<>]+>")


def new_issue_url(repository, title, body):
    server = env("GITHUB_SERVER_URL", "https://github.com")
    return f"{server}/{repository}/issues/new?" + urllib.parse.urlencode(
        {"title": title, "body": body}, quote_via=urllib.parse.quote)


def issue_steps(issue, retry, repository, pull):
    """Steps that create the tracking issue a suggested note refers to with `#<...>`, then post the note.
    A description too long for a URL is shown in the comment to paste into the pre-filled form."""
    url = new_issue_url(repository, issue["title"], issue["body"])
    pasted = ""
    if len(url) > MAX_ISSUE_URL:
        where = f" on #{pull}" if pull else ""
        url = new_issue_url(repository, issue["title"],
                            f"Paste the issue description from the stop comment{where}: expand **Issue description**.")
        pasted = ("\n\n<details><summary>Issue description</summary>\n\n````markdown\n"
                  + issue["body"] + "\n````\n\n</details>")
    return ("**Recommended:** track the deferred work in an issue, then continue with your decision.\n\n"
            f"1. **[Open a pre-filled tracking issue]({url})**, review it and click **Create**. Its "
            "`## Spec input` section can later start a new spec with `/speckit-specify #<number>`."
            + (" The form asks you to paste the description shown below." if pasted else "")
            + "\n2. Comment this on the pull request, with the new issue's number in place of the "
            "`#<...>` placeholder. The next attempt follows your note as your decision for the "
            "stopped work.\n\n" + command_block(f"/retry {retry}") + pasted)


def stop_comment(reason, url, branch, retry="", issue=None, repository="", pull=0):
    """The comment of a stopped implementation: one recommended `/retry` to continue, with the others
    collapsed. `retry` is the note the agent suggests; without one, fixing the cause comes first.
    `issue` ({title, body}) adds a pre-filled tracking-issue link when the note needs its number."""
    head = f"Implement stopped: {reason}\n\nRun: {url}\n\n"
    fix = f"Fix the cause yourself on `{branch}`, then continue with a plain `/retry`."
    decide = ("Decide how the agent should finish the stopped work, then continue with "
              "`/retry <your decision>`; the next attempt follows your note.")
    if retry:
        others = f"\n\n<details><summary>Other ways to continue</summary>\n\n- {decide}\n- {fix}\n\n</details>"
        if issue and repository and ISSUE_PLACEHOLDER.search(retry):
            return head + issue_steps(issue, retry, repository, pull) + others
        placeholder = (" Replace each `<...>` placeholder first, for example with the number of an "
                       "issue you create." if re.search(r"<[^<>]+>", retry) else "")
        return (head + "**Recommended:** comment this on the pull request. The next attempt follows "
                "your note as your decision for the stopped work." + placeholder + "\n\n"
                + command_block(f"/retry {retry}") + others)
    return (head + f"**Recommended:** {fix}\n\n" + command_block("/retry")
            + f"\n\n<details><summary>Other ways to continue</summary>\n\n- {decide}\n\n</details>")


def section(text, title):
    """The body of a `## <title>` section of a Markdown file, up to the next `## ` heading."""
    match = re.search(rf"^## {re.escape(title)}[ \t]*\r?\n(.*?)(?=^## |\Z)", text, re.MULTILINE | re.DOTALL)
    return match.group(1) if match else ""


def open_decisions(text):
    """(heading, title) of each Open spec decision in learnings.md that has no `**Answer**` yet."""
    body = re.sub(r"<!--.*?-->", "", section(text, "Open spec decisions"), flags=re.DOTALL)
    entries = re.split(r"^(?=### )", body, flags=re.MULTILINE)
    return [(match.group(1), match.group(2).strip()) for entry in entries
            if (match := re.match(r"### (OD\d+):\s*(.+)", entry)) and "**Answer**" not in entry]


def human_checks(text):
    """(ID, evidence) of each ledger.md row whose result is `needs human verification`."""
    rows = []
    for line in text.splitlines():
        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        if line.lstrip().startswith("|") and len(cells) >= 3 and cells[1] == "needs human verification":
            rows.append((cells[0], cells[2]))
    return rows


def handoff_comment(repository, branch, spec):
    """What the reviewer must decide or check before merging, or "" when nothing is left."""
    folder = Path("specs") / spec
    read = lambda name: (folder / name).read_text(encoding="utf-8") if (folder / name).exists() else ""
    decisions, checks = open_decisions(read("learnings.md")), human_checks(read("ledger.md"))
    if not (decisions or checks):
        return ""
    base = f"{env('GITHUB_SERVER_URL', 'https://github.com')}/{repository}/blob/{branch}/specs/{spec}"
    lines = ["### Before merging", ""]
    if decisions:
        lines += [f"**Open spec decisions** ({len(decisions)}): the spec does not settle these, and the "
                  f"implementation follows one reading. Details in [learnings.md]({base}/learnings.md).", ""]
        lines += [f"- {heading}: {title}" for heading, title in decisions]
        lines += ["", "Answer each in a review comment. An answer that refines the spec becomes a task when you "
                  "submit **Request changes**; one that changes what the spec states needs a follow-up spec "
                  "with a `## Supersedes` section; one that needs no change is recorded under the decision as "
                  "`- **Answer**: …`.", ""]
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
                run.log("Marked the spec Implemented, the pull request ready for review and requested Copilot.")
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
    """The review step: Build passed on the commit decide resolved, so mark the spec Implemented, the pull
    request ready for review and request Copilot. Fails when the branch moved since that commit."""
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
