"""Drive one step of GitHub implementation for a spec on its `specs/<spec-id>` branch.

  implement.py decide   First merge the default branch into the spec branch: push a clean merge, or
                        choose `merge` so the agent resolves its conflicts. Then choose the step:
                        `task` (next open task), `converge`, `test`, `stop`, or `skip` when the
                        issue is no longer implementing.
                        Writes `action`, `spec`, `pull_request`, `open` and `reason` to GITHUB_OUTPUT.
  implement.py failures Write the blocks whose `test` job failed in this run to GITHUB_OUTPUT as
                        `blocks=platform,client`, so the proof run repeats only those.
  implement.py finish   Act on the step's result: dispatch the next run, add test-fix tasks, mark the
                        spec Implemented and the pull request ready for review, or stop with
                        `speckit:status:failed`.

Each workflow and script runs from the default branch; spec files are checked out from `BRANCH`.
Each run does one step and dispatches the next run on the default branch. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_REF_NAME, DEFAULT_BRANCH, BRANCH,
GITHUB_RUN_ID, GITHUB_SERVER_URL, GITHUB_OUTPUT, and the workflow inputs ISSUE, CONVERGED,
CONVERGE_ROUND, FIX_ROUND. `decide` reads SYNC_TOKEN (`app` when the checkout uses the Spec Kit
app token, which can push workflow files; `failed` when the app is configured but its token could
not be created). `finish` also reads ACTION, OPEN, AGENT_RESULT,
PUBLISH_RESULT, PUSHED, TEST_RESULT and PROOF_RESULT. The agent and publish jobs use agent.py,
specify.py and prompt-*.md.
"""

import json
import os
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
import tasks  # noqa: E402
from gitops import commit_and_push  # noqa: E402
from github import (COPILOT_REVIEWER, MARKER, STATUS_PREFIX, command_block, from_env,  # noqa: E402
                    label_names, summary)

WORKFLOW = "speckit-implement.yml"
WORKFLOW_SOURCE = Path(__file__).resolve().parents[3]
SPECS_SCRIPT = WORKFLOW_SOURCE / "extensions" / "herberger" / "scripts" / "specs.py"
MAX_CONVERGE_ROUNDS = 3
MAX_FIX_ROUNDS = 3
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


def decide_action(open_ids, converged, converge_round):
    """Return (action, reason) for a branch state."""
    if open_ids:
        return "task", open_ids[0]
    if not converged:
        if converge_round >= MAX_CONVERGE_ROUNDS:
            return "stop", f"Converge appended tasks {MAX_CONVERGE_ROUNDS} times in a row without converging."
        return "converge", "converge"
    return "test", "build and test"


def failed_block_jobs(github, stage):
    """Return {block: job} for the failed block jobs of a Build and test stage (`test` or `proof`)."""
    jobs = github.paginate(f"actions/runs/{env('GITHUB_RUN_ID')}/jobs?per_page=100", key="jobs")
    prefix = f"{stage} / "
    return {job["name"][len(prefix):]: job for job in jobs
            if job.get("conclusion") == "failure" and job["name"].startswith(prefix)
            and job["name"] != f"{prefix}changes"}


def failures():
    blocks = sorted(failed_block_jobs(from_env(agent="speckit-implement"), "test"))
    output(blocks=",".join(blocks))
    summary("Spec Kit implement: failed blocks", [", ".join(blocks) or "No block job failed."])
    return 0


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


def find_pull(github, branch):
    owner = github.repository.split("/")[0]
    pulls = github.get(f"pulls?head={owner}:{branch}&state=open")
    return pulls[0] if pulls else None


def decide():
    validate_target()
    github = from_env(agent="speckit-implement")
    branch, issue_number = env("BRANCH"), env("ISSUE")
    spec = branch[len("specs/"):]
    issue = github.get(f"issues/{issue_number}")
    marker = MARKER.search(issue.get("body") or "")
    pull = find_pull(github, branch) if spec else None
    reason, action = None, "stop"
    if not spec or not marker or marker.group(1) != spec:
        reason = f"Branch `{branch}` does not belong to the spec of issue #{issue_number}."
    elif IMPLEMENTING not in label_names(issue):
        reason, action = f"Issue #{issue_number} is not `{IMPLEMENTING}`; nothing to do.", "skip"
    elif pull is None:
        reason = f"No open pull request exists for `{branch}`."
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
    if not reason:
        action, reason = decide_action(open_ids, env("CONVERGED") == "true", int(env("CONVERGE_ROUND", "0")))
    output(action=action, spec=spec, pull_request=(pull or {}).get("number", ""), open=len(open_ids),
           reason=json.dumps(reason))
    summary(f"Spec Kit implement: {action}", [reason])
    return 0


class Run:
    def __init__(self, github):
        self.github = github
        self.issue, self.branch = int(env("ISSUE")), env("BRANCH")
        self.default_branch = env("DEFAULT_BRANCH", "main")
        self.spec = self.branch[len("specs/"):]
        self.pull = int(env("PULL_REQUEST") or 0)
        self.url = f"{env('GITHUB_SERVER_URL', 'https://github.com')}/{github.repository}/actions/runs/{env('GITHUB_RUN_ID')}"
        self.inputs = {"issue": self.issue, "branch": self.branch, "converged": env("CONVERGED", "false"),
                       "converge_round": int(env("CONVERGE_ROUND", "0")), "fix_round": int(env("FIX_ROUND", "0"))}
        self.lines = []

    def log(self, message):
        print(message)
        self.lines.append(message)

    def next(self, **changes):
        inputs = {**self.inputs, **changes}
        open_ids = tasks.open_tasks(tasks_text(self.spec))
        action, reason = decide_action(open_ids, inputs["converged"] == "true", inputs["converge_round"])
        inputs["reason"] = reason if action != "stop" else "stop"
        self.github.dispatch(WORKFLOW, self.default_branch, inputs)
        self.log(f"Dispatched the next run: {inputs['reason']}.")

    def fail(self, reason):
        issue = self.github.get(f"issues/{self.issue}")
        labels = [l for l in label_names(issue) if not l.startswith(STATUS_PREFIX)] + [FAILED]
        self.github.set_labels(self.issue, labels)
        message = (f"Spec Kit implement stopped: {reason}\n\nRun: {self.url}\n\n"
                   f"Fix the cause, then comment on the pull request to continue:\n\n"
                   + command_block("/retry"))
        self.github.comment(self.issue, message)
        if self.pull:
            self.github.comment(self.pull, message)
        self.log(f"Stopped with `{FAILED}`: {reason}")

    def add_fix_tasks(self, stage):
        failed = failed_block_jobs(self.github, stage)
        descriptions = [f"Fix the failing `{name}` job of Build and test: {job['html_url']}"
                        for name, job in sorted(failed.items())] or [
            f"Fix the failing Build and test run: {self.url}"]
        path = Path("specs") / self.spec / "tasks.md"
        text, ids = tasks.append(path.read_text(encoding="utf-8"), "Test fixes", descriptions)
        path.write_text(text, encoding="utf-8", newline="")
        commit_and_push(self.branch, f"Add test fix tasks {', '.join(ids)}", spec=self.spec)
        self.log(f"Added {', '.join(ids)} for the failed test jobs.")

    def request_reviews(self):
        """Request only Copilot; speckit-review requests the assignees once a Copilot review has no findings."""
        if self.github.request_reviews(self.pull, [COPILOT_REVIEWER], self.log):
            return "Copilot reviews it first; the assignees are asked to review once Copilot has no findings."
        return ("Copilot could not be requested; request it from the pull request's Reviewers menu. The "
                "assignees are asked to review once a Copilot review has no findings.")

    def complete(self):
        subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", f"specs/{self.spec}", "Implemented"],
                       check=True)
        commit_and_push(self.branch, "Mark Implemented", spec=self.spec)
        pull = self.github.get(f"pulls/{self.pull}")
        if pull.get("draft"):
            self.github.set_draft(pull["node_id"], False)
        reviews = self.request_reviews()
        message = (f"Every task is done, converge found no gaps and Build and test passed ({self.url}). "
                   f"The pull request is ready for review. {reviews} To add tasks, comment on the pull "
                   "request with one line per task:\n\n" + command_block("/task <what to change>"))
        self.github.comment(self.issue, message)
        self.log("Marked the spec Implemented and the pull request ready for review.")


def agent_succeeded(agent_result, publish_result):
    """The agent finished and its commits, if any, were pushed; publish is skipped without commits."""
    return agent_result == "success" and publish_result in ("", "success", "skipped")


def finish():
    validate_target()
    run = Run(from_env(agent="speckit-implement"))
    action, before = env("ACTION"), int(env("OPEN", "0"))
    try:
        if action == "skip":
            run.log("Nothing to do.")
        elif action == "stop":
            run.fail(json.loads(env("REASON", '"Implementation cannot continue."')))
        elif action == "task":
            remaining = len(tasks.open_tasks(tasks_text(run.spec)))
            if not agent_succeeded(env("AGENT_RESULT"), env("PUBLISH_RESULT")) or not env("PUSHED") \
                    or remaining >= before:
                run.fail("The agent did not complete the next task. Its run explains what is missing.")
            else:
                run.next()
        elif action == "merge":
            if not agent_succeeded(env("AGENT_RESULT"), env("PUBLISH_RESULT")) or not env("PUSHED"):
                run.fail(manual_merge(run.branch, run.default_branch,
                                      f"The agent could not resolve the conflicts of merging `{run.default_branch}`. "
                                      "Its run explains why."))
            else:
                run.next()
        elif action == "converge":
            if not agent_succeeded(env("AGENT_RESULT"), env("PUBLISH_RESULT")):
                run.fail("Converge did not finish.")
            elif env("PUSHED"):
                run.next(converged="false", converge_round=run.inputs["converge_round"] + 1)
            else:
                run.next(converged="true", converge_round=0)
        elif action == "test":
            proved = env("PROOF_RESULT") not in ("", "skipped")
            result = env("PROOF_RESULT") if proved else env("TEST_RESULT")
            if result == "success":
                if tasks.open_tasks(tasks_text(run.spec)):
                    run.next(converged="false")
                else:
                    run.complete()
            elif run.inputs["fix_round"] + 1 > MAX_FIX_ROUNDS:
                run.fail(f"Build and test still fails after {MAX_FIX_ROUNDS} rounds of fix tasks.")
            else:
                run.add_fix_tasks("proof" if proved else "test")
                run.next(fix_round=run.inputs["fix_round"] + 1)
        else:
            run.fail(f"Unknown step `{action}`.")
    except (RuntimeError, subprocess.CalledProcessError) as error:
        run.fail(f"The workflow itself failed: {error}")
    summary("Spec Kit implement", run.lines)
    return 0


if __name__ == "__main__":
    command = sys.argv[1] if len(sys.argv) > 1 else ""
    if command not in ("validate", "decide", "failures", "finish"):
        print(__doc__)
        sys.exit(2)
    if command == "failures":
        sys.exit(failures())
    if command == "validate":
        try:
            validate_target()
        except ValueError as error:
            print(f"error: {error}", file=sys.stderr)
            sys.exit(1)
        sys.exit(0)
    sys.exit(decide() if command == "decide" else finish())
