"""Run the Agent with Copilot CLI and publish its commits.

  agent.py run       In the read-only agent job, on the checked-out spec branch: run one Copilot CLI
                     session per prompt-<purpose>.md (each with prompt-rules.md) and check the
                     commits. MODE `task` runs `implement` for the first incomplete phase; when it
                     reports `failing`, up to MAX_FIX_SESSIONS `fix` sessions follow, each with a
                     fresh context that gets only the failures and the commits. MODE `converge`
                     runs `converge`. MODE `merge` starts merging the default branch and runs
                     `merge` to resolve its conflicts in one merge commit. MODE `analyze` downloads
                     the logs of this workflow run's failed `test / <block>` jobs and runs `analyze`,
                     which either appends fix tasks to tasks.md (`committed`), blames the environment
                     (`environment`) or gives up (`noop`). Analysis and converge may only append
                     one new `## Phase N: Test fixes` or `## Phase N: Convergence` section of new,
                     unchecked tasks, so each round is implemented as one phase. Saves `base`, `upstream`
                     for a merge, `result.json`, a `result-<session>.json` and
                     `session-<session>.md` per session and, for outcome `committed`,
                     `agent.bundle` in $RUNNER_TEMP/speckit-agent for upload. Outputs `outcome`,
                     `reason` (a JSON string) and, for `noop`, `retry` (a JSON string): the `/retry`
                     note a session suggests so a maintainer's decision lets the next attempt finish,
                     and `issue` (a JSON object, `{}` when none): the tracking issue that note refers
                     to, whose `## Spec input` section can start a new spec.
                     NOTE, the note of the `/retry` that continued implementation, reaches every
                     session's prompt.
                     A phase that still fails becomes `noop`; `noop` drops this run's commits and
                     succeeds with its reason in the summary, so the caller's finish step stops.
  agent.py publish   In the publish job, on a fresh checkout of the spec branch: check the bundle in
                     AGENT_OUTPUT again, replay its commits when the branch moved meanwhile (fails on
                     conflicts, and always for a merge) and push with the job token. Outputs
                     `push_commit_sha`.

The agent has no write token: only `publish`, which runs from a clean checkout and repeats every
check, can change the branch. Environment: SPEC, MODE, PULL_REQUEST, NOTE, MODEL, DEFAULT_BRANCH,
GITHUB_REPOSITORY, GITHUB_RUN_ID, RUNNER_TEMP, AGENT_OUTPUT, GITHUB_OUTPUT, GITHUB_STEP_SUMMARY and
optional MAX_AI_CREDITS.
Standard library only.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
from copilot import copilot_command, validate_ai_credit_cap  # noqa: E402,F401

PROMPTS = Path(__file__).resolve().parent
SPEC_ID = re.compile(r"^\d{8}-\d{6}-[a-z0-9]+(?:-[a-z0-9]+)*$")
PURPOSES = {"task": "implement", "converge": "converge", "merge": "merge", "analyze": "analyze"}
OUTCOMES = {"implement": {"committed", "failing", "noop"},
            "converge": {"committed", "converged", "noop"},
            "fix": {"committed", "failing", "noop"},
            "merge": {"committed", "noop"},
            "analyze": {"committed", "environment", "noop"}}
# The phase heading each appending mode writes; the implement workflow runs each phase in one run.
APPENDED_PHASES = {"analyze": "Test fixes", "converge": "Convergence"}
TEST_STAGE = "test / "
CONFLICT_MARKER = re.compile(r"^(?:<{7}|>{7})(?: |$)", re.MULTILINE)
MAX_FIX_SESSIONS = 2
TEST_PATHS = (re.compile(r"(?:^|[/._-])(?:tests?|__tests__)(?:[/._-]|$)", re.IGNORECASE),
              re.compile(r"Tests?(?:/|\.)"), re.compile(r"\.spec\.[^/.]+$"))
PROTECTED = ".github/workflows/"
WORKFLOW_SOURCE = "workflow-source/"
# A copy of the branch's block actions, run instead of the checkout the agent edits.
ACTIONS_SOURCE = "actions-source/"
BOT_NAME = "github-actions[bot]"
BOT_EMAIL = "41898282+github-actions[bot]@users.noreply.github.com"


def git(*args):
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True,
                          encoding="utf-8", errors="replace").stdout.strip()


def output(**values):
    path = os.environ.get("GITHUB_OUTPUT")
    for key, value in values.items():
        print(f"{key}={value}")
        if path:
            with open(path, "a", encoding="utf-8") as handle:
                handle.write(f"{key}={value}\n")


def summary(text):
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8") as handle:
            handle.write(text + "\n")


def render(template, **values):
    """Replace `{{name}}` placeholders; every placeholder must have a value."""
    for name, value in values.items():
        template = template.replace("{{" + name + "}}", str(value))
    left = sorted(set(re.findall(r"\{\{\s*([^}]*?)\s*\}\}", template)))
    if left:
        raise ValueError(f"The prompt has placeholders without a value: {', '.join(left)}.")
    return template


def prompt(purpose, **values):
    """prompt-<purpose>.md with prompt-rules.md in place of `{{rules}}`, all placeholders filled."""
    rules = (PROMPTS / "prompt-rules.md").read_text(encoding="utf-8")
    text = (PROMPTS / f"prompt-{purpose}.md").read_text(encoding="utf-8").replace("{{rules}}", rules)
    return render(text, **values)


def discard_local_work(base):
    """Keep an incomplete phase's local commits and files out of the publish bundle."""
    git("reset", "--hard", base)
    git("clean", "-fd")


def read_result(path, purpose):
    """(outcome, reason, failures) from the result file a session writes."""
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except FileNotFoundError:
        raise ValueError("The agent ended without writing its result file.") from None
    except ValueError as error:
        raise ValueError(f"The agent's result file is not valid JSON: {error}.") from None
    if not isinstance(data, dict):
        raise ValueError("The agent's result file is not a JSON object.")
    outcome, reason = str(data.get("outcome") or ""), str(data.get("reason") or "").strip()
    if outcome not in OUTCOMES[purpose]:
        raise ValueError(f"Outcome `{outcome}` is not one of {sorted(OUTCOMES[purpose])} for `{purpose}`.")
    if outcome == "noop" and not reason:
        raise ValueError("Outcome `noop` needs a reason.")
    failures = data.get("failures") or []
    if outcome == "failing":
        if not isinstance(failures, list) or not failures or not all(
                isinstance(item, dict) and str(item.get("command") or "").strip() for item in failures):
            raise ValueError("Outcome `failing` needs `failures`, each with the `command` that fails.")
    else:
        failures = []
    return outcome, reason, failures


def read_retry(path):
    """The one-line `/retry` note a session suggests for a maintainer, or an empty string."""
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return ""
    retry = data.get("retry") if isinstance(data, dict) else None
    return " ".join(retry.split())[:500] if isinstance(retry, str) else ""


def read_issue(path):
    """The tracking issue a session suggests with its `/retry` note as {title, body}, or None."""
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    issue = data.get("issue") if isinstance(data, dict) else None
    if not isinstance(issue, dict):
        return None
    title, body = issue.get("title"), issue.get("body")
    if not isinstance(title, str) or not isinstance(body, str) or not title.strip() or not body.strip():
        return None
    return {"title": " ".join(title.split())[:200], "body": body.strip()[:20000]}


def format_failures(failures):
    """Markdown list of failing commands with their tests, for the fix prompt and the summary."""
    lines = []
    for item in failures:
        error = str(item.get("error") or "").strip()
        lines.append(f"- `{str(item['command']).strip()}`" + (f": {error}" if error else ""))
        lines += [f"  - {test}" for test in item.get("tests") or [] if str(test).strip()]
    return "\n".join(lines)


def is_test_path(path):
    return any(pattern.search(path) for pattern in TEST_PATHS)


def has_spec_trailer(spec, message):
    return re.search(rf"^Spec:[ \t]*{re.escape(spec)}[ \t]*$", message, re.MULTILINE) is not None


def commit_problems(spec, commits, files):
    """Reasons to refuse commits, given (sha, subject, message) triples and the changed file paths."""
    problems = [f"Commit {sha[:7]} `{subject}` has no `Spec: {spec}` trailer."
                for sha, subject, message in commits if not has_spec_trailer(spec, message)]
    problems += [f"`{path}` must not be changed by the agent." for path in files if is_protected(path)]
    return problems


def is_protected(path):
    return path.startswith((PROTECTED, WORKFLOW_SOURCE, ACTIONS_SOURCE))


def changed_paths(a, b):
    return {path for path in git("diff", "--name-only", a, b).splitlines() if path}


def has_conflict_markers(tip, path):
    shown = subprocess.run(["git", "show", f"{tip}:{path}"], check=False, capture_output=True,
                           text=True, encoding="utf-8", errors="replace")
    return shown.returncode == 0 and CONFLICT_MARKER.search(shown.stdout) is not None


def merge_problems(spec, base, upstream, tip):
    """Reasons to refuse a merge result: it must be one merge commit of `upstream` into `base`.

    Files that differ from both parents are the agent's resolutions; they follow the commit rules
    and must not keep conflict markers.
    """
    parents = git("rev-list", "--parents", "-n", "1", tip).split()[1:]
    if parents != [base, upstream]:
        return [f"The result is not one merge commit of {upstream[:7]} into {base[:7]}."]
    message = git("log", "-1", "--format=%B", tip)
    problems = [] if has_spec_trailer(spec, message) else [f"Merge commit {tip[:7]} has no `Spec: {spec}` trailer."]
    resolved = sorted(changed_paths(base, tip) & changed_paths(upstream, tip))
    problems += [f"`{path}` must not be changed by the agent." for path in resolved if is_protected(path)]
    problems += [f"`{path}` still has conflict markers." for path in resolved if has_conflict_markers(tip, path)]
    return problems


def start_merge(upstream):
    """Merge `upstream` without committing; returns the conflicted paths."""
    subprocess.run(["git", "merge", "--no-ff", "--no-commit", upstream], check=False, capture_output=True)
    return [path for path in git("diff", "--name-only", "--diff-filter=U").splitlines() if path]


def abort_merge():
    subprocess.run(["git", "merge", "--abort"], check=False, capture_output=True)


def commits_between(base, tip, first_parent=False):
    log = git("log", *(["--first-parent"] if first_parent else []), "--format=%H%x00%s%x00%B%x1e", f"{base}..{tip}")
    commits = [tuple(record.strip("\n").split("\0", 2)) for record in log.split("\x1e") if record.strip()]
    files = [path for path in git("diff", "--name-only", base, tip).splitlines() if path]
    return commits, files


def outcome_problems(outcome, commits):
    if outcome == "committed" and not commits:
        return ["The agent reported `committed` but made no commit."]
    if outcome != "committed" and commits:
        return [f"The agent reported `{outcome}` but made {len(commits)} commit(s)."]
    return []


def mode_problems(mode, spec, files, base="", tip=""):
    """Analysis and converge may only append tasks: they change nothing but the spec's tasks.md, and
    only at its end. Converge may also keep the spec's learnings.md (preset `learnings`) and
    ledger.md (preset `ledger`). Implementation reads the spec artifacts: under `specs/` it only
    checks off tasks in the spec's tasks.md."""
    if mode == "task":
        return implement_problems(spec, files, base, tip)
    if mode not in ("analyze", "converge"):
        return []
    step = "the analysis" if mode == "analyze" else "converge"
    tasks_md = f"specs/{spec}/tasks.md"
    kept = {f"specs/{spec}/learnings.md", f"specs/{spec}/ledger.md"}
    allowed = {tasks_md} | (kept if mode == "converge" else set())
    also = " and keeps `learnings.md` and `ledger.md`" if mode == "converge" else ""
    problems = [f"`{path}` must not be changed by {step}; it only appends tasks to `{tasks_md}`{also}."
                for path in sorted(files) if path not in allowed]
    if base and tip and tasks_md in files:
        before, after = show(base, tasks_md), show(tip, tasks_md)
        if not appends_only(before, after):
            problems.append(f"{step.capitalize()} changed existing content of `{tasks_md}`; it may only append.")
        else:
            problems += appended_phase_problems(step, APPENDED_PHASES[mode], before, after)
    return problems


TASK_CHECKBOX = re.compile(r"^(\s*- \[)[ xX](\] T\d+\b)", re.MULTILINE)
PHASE_HEADING = re.compile(r"^## Phase \d+: (.+?)\s*$")
# Tasks a human requested by reviewing the pull request; they may correct the spec's own documents.
REVIEW_PHASE = "Review fixes"


def implement_problems(spec, files, base, tip):
    """Design artifacts (spec, plan, research, data model, contracts, quickstart) are inputs that
    /speckit-plan writes and /speckit-implement only reads; drift between them and the code is
    reconciled through review, never on an implementation run's own initiative. Only tasks of a
    `Review fixes` phase, which a reviewer requested, may change the spec's documents."""
    tasks_md = f"specs/{spec}/tasks.md"
    before, after = (show(base, tasks_md), show(tip, tasks_md)) if base and tip and tasks_md in files else ("", "")
    review = bool(after) and checked_off_phases(before, after) == {REVIEW_PHASE}
    folder = f"specs/{spec}/"
    problems = [f"`{path}` must not be changed by implementation; spec artifacts are its input, and it "
                f"only checks off tasks in `{tasks_md}` (except in a `{REVIEW_PHASE}` phase)."
                for path in sorted(files)
                if path.startswith("specs/") and path != tasks_md and not (review and path.startswith(folder))]
    if after and not checks_off_only(before, after):
        problems.append(f"Implementation changed `{tasks_md}` beyond checking off tasks.")
    return problems


def checked_off_phases(before, after):
    """Titles of the phases whose tasks `after` checks off."""
    phases, title = set(), ""
    for line, changed in zip(before.splitlines(), after.splitlines()):
        heading = PHASE_HEADING.match(line)
        title = heading.group(1) if heading else title
        if line != changed:
            phases.add(title)
    return phases


def checks_off_only(before, after):
    """True when `after` differs from `before` only by task checkboxes turned from `[ ]` to `[X]`."""
    old, new = before.splitlines(keepends=True), after.splitlines(keepends=True)
    if len(old) != len(new):
        return False
    for line, changed in zip(old, new):
        if line == changed:
            continue
        unchecked = TASK_CHECKBOX.match(line)
        mark = unchecked.end(1) if unchecked else 0
        if not unchecked or line[mark] != " " or changed[:mark] != line[:mark] \
                or changed[mark:mark + 1] not in ("x", "X") or changed[mark + 1:] != line[mark + 1:]:
            return False
    return True


def appended_phase_problems(step, title, before, after):
    """The text appended to tasks.md must be one new `## Phase N: <title>` section, numbered after the
    last phase, holding only new unchecked tasks: the implement workflow runs it as one phase."""
    added = after[len(before):].replace("\r\n", "\n")
    if not added.strip():
        return []
    expected = f"`## Phase N: {title}`"
    headings = re.findall(r"^## .*$", added, re.MULTILINE)
    if len(headings) != 1 or not added.lstrip("\n").startswith("## "):
        return [f"{step.capitalize()} must append exactly one {expected} section and nothing before it."]
    heading = re.fullmatch(r"## Phase (\d+): (.+?)\s*", headings[0])
    numbers = [int(number) for number in re.findall(r"^## Phase (\d+)\b", before.replace("\r\n", "\n"),
                                                    re.MULTILINE)]
    number = max(numbers, default=0) + 1
    if not heading or heading.group(2) != title or int(heading.group(1)) != number:
        return [f"{step.capitalize()} must append its tasks under `## Phase {number}: {title}`, "
                f"not `{headings[0].strip()}`."]
    tasks = re.findall(r"^- \[( |x|X)\] T(\d+)\b", added, re.MULTILINE)
    last = max((int(task_id) for task_id in re.findall(r"^- \[[ xX]\] T(\d+)\b", before, re.MULTILINE)), default=0)
    if not tasks:
        return [f"{step.capitalize()} appended `{headings[0].strip()}` without tasks."]
    if any(mark != " " for mark, _ in tasks) or any(int(task_id) <= last for _, task_id in tasks):
        return [f"{step.capitalize()} must append only new, unchecked tasks numbered after T{last:03d}."]
    return []


def show(commit, path):
    shown = subprocess.run(["git", "show", f"{commit}:{path}"], check=False, capture_output=True,
                           text=True, encoding="utf-8", errors="replace")
    return shown.stdout if shown.returncode == 0 else ""


def appends_only(before, after):
    """True when `after` keeps all of `before`, line endings included, and only adds lines after it.

    When `before` has no final line break, the appended text must start one, so the last existing
    line is not extended.
    """
    if not after.startswith(before):
        return False
    return not before or before.endswith("\n") or after[len(before):len(before) + 1] in ("", "\r", "\n")


def failed_test_jobs(jobs):
    """{block: job} for the failed `test / <block>` jobs of Build, without its `changes` job."""
    return {job["name"][len(TEST_STAGE):]: job for job in jobs
            if job.get("conclusion") == "failure" and job.get("name", "").startswith(TEST_STAGE)
            and job["name"] != f"{TEST_STAGE}changes"}


def gh(*args):
    return subprocess.run(["gh", *args], check=True, capture_output=True, text=True,
                          encoding="utf-8", errors="replace").stdout


ANSI_ESCAPE = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)")


def job_log(repository, job_id):
    """A job's log without terminal escape sequences. Test runners colour their output, and `gh api`
    refuses to print escape sequences unless allowed."""
    return ANSI_ESCAPE.sub("", gh("api", "--allow-escape-sequences", f"repos/{repository}/actions/jobs/{job_id}/logs"))


def download_failed_logs(repository, run_id, folder):
    """Save each failed test job's log as <block>.log in `folder`; returns the markdown list for the prompt.

    Job logs are read through the API because `gh run view --log-failed` waits for the whole run.
    """
    lines = gh("api", "--paginate", f"repos/{repository}/actions/runs/{run_id}/jobs?per_page=100",
               "--jq", ".jobs[]").splitlines()
    failed = failed_test_jobs([json.loads(line) for line in lines if line.strip()])
    folder.mkdir(parents=True, exist_ok=True)
    items = []
    for block, job in sorted(failed.items()):
        log = folder / f"{block}.log"
        try:
            log.write_text(job_log(repository, job["id"]), encoding="utf-8")
            where = f"log `{log}`"
        except subprocess.CalledProcessError as error:
            where = f"log not available ({(error.stderr or '').strip()[:200]})"
        items.append(f"- `{block}`: {job.get('html_url', '')}, {where}")
    return "\n".join(items) or f"- No failed `test / <block>` job was found in run {run_id}; read the run's jobs."


def spec_from_env():
    spec = os.environ.get("SPEC", "")
    if not SPEC_ID.match(spec):
        raise ValueError(f"`{spec}` is not a spec ID.")
    return spec


def session(out, purpose, name, values, model, max_ai_credits):
    """Run one Copilot CLI session with a fresh context; returns its (outcome, reason, failures)."""
    result = out / f"result-{name}.json"
    result.unlink(missing_ok=True)
    text = prompt(purpose, result=result, **values)
    command = copilot_command(text, out / f"session-{name}.md", model, max_ai_credits)
    code = subprocess.run(command, check=False).returncode
    if code != 0:
        raise RuntimeError(f"Copilot CLI exited with code {code} in the `{name}` session.")
    return read_result(result, purpose)


def run_sessions(purpose, start, commits_so_far):
    """Run the purpose's session, then fresh `fix` sessions while the phase reports `failing`.

    `start(purpose, name, values)` runs one session; `commits_so_far()` lists this run's commits.
    A phase that still fails after MAX_FIX_SESSIONS becomes `noop`. Returns (outcome, reason,
    number of fix sessions).
    """
    outcome, reason, failures = start(purpose, purpose, {})
    attempt = 0
    while outcome == "failing" and attempt < MAX_FIX_SESSIONS:
        attempt += 1
        outcome, reason, failures = start("fix", f"fix-{attempt}", {
            "failures": format_failures(failures), "commits": commits_so_far() or "(none)",
            "attempt": attempt, "attempts": MAX_FIX_SESSIONS})
    if outcome == "failing":
        reason = (f"The phase's tests still fail after {attempt} fix session(s). {reason}".strip()
                  + "\n\n" + format_failures(failures))
        outcome = "noop"
    return outcome, reason, attempt


def run():
    spec, mode, pull = spec_from_env(), os.environ.get("MODE", ""), os.environ.get("PULL_REQUEST", "")
    if mode not in PURPOSES:
        raise ValueError(f"`{mode}` is not a mode.")
    if not pull.isdigit():
        raise ValueError(f"`{pull}` is not a pull request number.")
    model, cap = os.environ.get("MODEL"), os.environ.get("MAX_AI_CREDITS")
    validate_ai_credit_cap(cap)
    out = Path(os.environ["RUNNER_TEMP"]) / "speckit-agent"
    out.mkdir(parents=True, exist_ok=True)
    (out / "result.json").unlink(missing_ok=True)

    exclude = Path(git("rev-parse", "--git-path", "info/exclude"))
    exclude.parent.mkdir(parents=True, exist_ok=True)
    with exclude.open("a", encoding="utf-8") as handle:
        handle.write(f"\n/{WORKFLOW_SOURCE}\n/{ACTIONS_SOURCE}\n")
    git("config", "user.name", BOT_NAME)
    git("config", "user.email", BOT_EMAIL)
    base = git("rev-parse", "HEAD")
    (out / "base").write_text(base, encoding="utf-8")

    values = {"spec": spec, "pull_request": pull, "repository": os.environ.get("GITHUB_REPOSITORY", ""),
              "note": os.environ.get("NOTE", "").strip() or "None."}
    fix_base = []
    suggested = {"retry": "", "issue": None}

    def start(purpose, name, extra):
        if purpose == "fix" and not fix_base:
            fix_base.append(git("rev-parse", "HEAD"))
        result = session(out, purpose, name, {**values, **extra}, model, cap)
        suggested["retry"] = read_retry(out / f"result-{name}.json")
        suggested["issue"] = read_issue(out / f"result-{name}.json")
        return result

    upstream = ""
    (out / "upstream").unlink(missing_ok=True)
    if mode == "merge":
        default_branch = os.environ.get("DEFAULT_BRANCH") or "main"
        upstream = git("rev-parse", f"origin/{default_branch}")
        (out / "upstream").write_text(upstream, encoding="utf-8")
        conflicts = start_merge(upstream)
        message = ["-m", f"Merge {default_branch} into specs/{spec}", "-m", f"Spec: {spec}"]
        if not conflicts:
            git("commit", *message)
            outcome, reason, fixes = "committed", f"`{default_branch}` merged without conflicts.", 0
        else:
            outcome, reason, _ = start("merge", "merge", {
                "default_branch": default_branch, "conflicts": "\n".join(f"- `{path}`" for path in conflicts)})
            fixes = 0
        if outcome == "noop":
            abort_merge()
    elif mode == "analyze":
        run_id = os.environ.get("GITHUB_RUN_ID", "")
        failed = download_failed_logs(values["repository"], run_id, out / "logs")
        outcome, reason, _ = start("analyze", "analyze", {"run_id": run_id, "failed": failed})
        fixes = 0
    else:
        outcome, reason, fixes = run_sessions(PURPOSES[mode], start,
                                              lambda: git("log", "--format=%h %s", f"{base}..HEAD"))
    if outcome == "noop":
        discard_local_work(base)
    commits, files = commits_between(base, "HEAD", first_parent=bool(upstream))
    if git("status", "--porcelain"):
        print("::warning::The agent left uncommitted changes; they are not published.")
    if upstream and outcome == "committed":
        problems = merge_problems(spec, base, upstream, git("rev-parse", "HEAD"))
    else:
        problems = outcome_problems(outcome, commits) + commit_problems(spec, commits, files) \
            + mode_problems(mode, spec, files, base, git("rev-parse", "HEAD"))
    if problems:
        for problem in problems:
            print(f"::error::{problem}")
        return 1
    changed_tests = []
    if outcome == "committed":
        git("bundle", "create", str(out / "agent.bundle"), "HEAD", f"^{base}")
        if fix_base:
            changed_tests = [path for path in git("diff", "--name-only", fix_base[0], "HEAD").splitlines()
                             if is_test_path(path)]
    retry = suggested["retry"] if outcome == "noop" else ""
    issue = suggested["issue"] if retry else None
    (out / "result.json").write_text(json.dumps({"outcome": outcome, "reason": reason, "retry": retry,
                                                 "issue": issue, "fix_sessions": fixes}), encoding="utf-8")
    output(outcome=outcome, reason=json.dumps(reason[:1500]), retry=json.dumps(retry),
           issue=json.dumps(issue or {}))
    summary(f"### Agent\n\n**{mode}** → `{outcome}`"
            + (f" after {fixes} fix session(s)" if fixes else "")
            + "".join(f"\n- {sha[:7]} {subject}" for sha, subject, _ in commits)
            + (f"\n\n{reason}" if reason else "")
            + ("\n\n**Review these tests changed by fix sessions:**"
               + "".join(f"\n- `{path}`" for path in changed_tests) if changed_tests else ""))
    if outcome == "noop":
        print(f"::warning::The agent made no change: {reason.splitlines()[0]}")
    return 0


def publish():
    spec = spec_from_env()
    out = Path(os.environ["AGENT_OUTPUT"])
    base = (out / "base").read_text(encoding="utf-8").strip()
    bundle = str(out / "agent.bundle")
    git("bundle", "verify", bundle)
    git("fetch", bundle, "HEAD")
    tip = git("rev-parse", "FETCH_HEAD")
    if subprocess.run(["git", "merge-base", "--is-ancestor", base, tip], check=False).returncode != 0:
        raise RuntimeError("The agent's commits do not build on the spec branch.")
    upstream_file = out / "upstream"
    upstream = upstream_file.read_text(encoding="utf-8").strip() if upstream_file.exists() else ""
    if upstream:
        problems = merge_problems(spec, base, upstream, tip)
    else:
        commits, files = commits_between(base, tip)
        problems = outcome_problems("committed", commits) + commit_problems(spec, commits, files) \
            + mode_problems(os.environ.get("MODE", ""), spec, files, base, tip)
    if problems:
        for problem in problems:
            print(f"::error::{problem}")
        return 1
    head = git("rev-parse", "HEAD")
    if head != base and upstream:
        raise RuntimeError(f"`specs/{spec}` moved from {base[:7]} to {head[:7]} while the agent merged; "
                           "the next run merges again.")
    if head != base:
        print(f"::notice::`specs/{spec}` moved from {base[:7]} to {head[:7]} while the agent ran; "
              "replaying the agent's commits on top.")
        git("config", "user.name", BOT_NAME)
        git("config", "user.email", BOT_EMAIL)
        try:
            git("cherry-pick", f"{base}..{tip}")
        except subprocess.CalledProcessError:
            subprocess.run(["git", "cherry-pick", "--abort"], check=False)
            raise RuntimeError(f"The agent's commits conflict with changes pushed to `specs/{spec}` "
                               "while it ran.") from None
        tip = git("rev-parse", "HEAD")
    git("push", "origin", f"{tip}:refs/heads/specs/{spec}")
    output(push_commit_sha=tip)
    return 0


if __name__ == "__main__":
    commands = {"run": run, "publish": publish}
    if len(sys.argv) != 2 or sys.argv[1] not in commands:
        print(__doc__)
        sys.exit(2)
    try:
        sys.exit(commands[sys.argv[1]]())
    except (ValueError, RuntimeError, OSError, subprocess.CalledProcessError) as error:
        print(f"::error::{error} {getattr(error, 'stderr', '') or ''}".strip())
        sys.exit(1)
