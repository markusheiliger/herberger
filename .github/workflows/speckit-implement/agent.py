"""Run the Spec Kit implement agent with Copilot CLI and publish its commits.

  agent.py run       In the read-only agent job, on the checked-out spec branch: render prompt.md,
                     run `copilot -p` with it, read the result file the agent writes and check its
                     commits. Saves `base`, `result.json`, `session.md` and, for outcome
                     `committed`, `agent.bundle` in $RUNNER_TEMP/speckit-agent for upload. Outputs
                     `outcome`. Outcome `noop` succeeds with its reason in the summary and no push,
                     so the caller's finish step handles it as before.
  agent.py publish   In the publish job, on a fresh checkout of the spec branch: check the bundle in
                     AGENT_OUTPUT again, replay its commits when the branch moved meanwhile (fails on
                     conflicts) and push with the job token. Outputs `push_commit_sha`.

The agent has no write token: only `publish`, which runs from a clean checkout and repeats every
check, can change the branch. Environment: SPEC, MODE, PULL_REQUEST, MODEL, GITHUB_REPOSITORY,
RUNNER_TEMP, AGENT_OUTPUT, GITHUB_OUTPUT, GITHUB_STEP_SUMMARY. Standard library only.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

PROMPT = Path(__file__).resolve().parent / "prompt.md"
SPEC_ID = re.compile(r"^\d{8}-\d{6}-[a-z0-9]+(?:-[a-z0-9]+)*$")
OUTCOMES = {"task": {"committed", "noop"}, "converge": {"committed", "converged", "noop"}}
PROTECTED = ".github/workflows/"
WORKFLOW_SOURCE = "workflow-source/"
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
        raise ValueError(f"prompt.md has placeholders without a value: {', '.join(left)}.")
    return template


def read_result(path, mode):
    """(outcome, reason) from the result file the agent writes."""
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except FileNotFoundError:
        raise ValueError("The agent ended without writing its result file.") from None
    except ValueError as error:
        raise ValueError(f"The agent's result file is not valid JSON: {error}.") from None
    if not isinstance(data, dict):
        raise ValueError("The agent's result file is not a JSON object.")
    outcome, reason = str(data.get("outcome") or ""), str(data.get("reason") or "").strip()
    if outcome not in OUTCOMES[mode]:
        raise ValueError(f"Outcome `{outcome}` is not one of {sorted(OUTCOMES[mode])} for mode `{mode}`.")
    if outcome == "noop" and not reason:
        raise ValueError("Outcome `noop` needs a reason.")
    return outcome, reason


def commit_problems(spec, commits, files):
    """Reasons to refuse commits, given (sha, subject) pairs and the changed file paths."""
    problems = [f"Commit {sha[:7]} `{subject}` does not start with `{spec}:`."
                for sha, subject in commits if not subject.startswith(f"{spec}:")]
    problems += [f"`{path}` must not be changed by the agent." for path in files
                 if path.startswith(PROTECTED) or path.startswith(WORKFLOW_SOURCE)]
    return problems


def commits_between(base, tip):
    log = git("log", "--format=%H%x00%s", f"{base}..{tip}")
    commits = [tuple(line.split("\0", 1)) for line in log.splitlines() if line]
    files = [path for path in git("diff", "--name-only", base, tip).splitlines() if path]
    return commits, files


def outcome_problems(outcome, commits):
    if outcome == "committed" and not commits:
        return ["The agent reported `committed` but made no commit."]
    if outcome != "committed" and commits:
        return [f"The agent reported `{outcome}` but made {len(commits)} commit(s)."]
    return []


def spec_from_env():
    spec = os.environ.get("SPEC", "")
    if not SPEC_ID.match(spec):
        raise ValueError(f"`{spec}` is not a spec ID.")
    return spec


def run():
    spec, mode, pull = spec_from_env(), os.environ.get("MODE", ""), os.environ.get("PULL_REQUEST", "")
    if mode not in OUTCOMES:
        raise ValueError(f"`{mode}` is not a mode.")
    if not pull.isdigit():
        raise ValueError(f"`{pull}` is not a pull request number.")
    out = Path(os.environ["RUNNER_TEMP"]) / "speckit-agent"
    out.mkdir(parents=True, exist_ok=True)
    result = out / "result.json"
    result.unlink(missing_ok=True)

    exclude = Path(git("rev-parse", "--git-path", "info/exclude"))
    exclude.parent.mkdir(parents=True, exist_ok=True)
    with exclude.open("a", encoding="utf-8") as handle:
        handle.write(f"\n/{WORKFLOW_SOURCE}\n")
    git("config", "user.name", BOT_NAME)
    git("config", "user.email", BOT_EMAIL)
    base = git("rev-parse", "HEAD")
    (out / "base").write_text(base, encoding="utf-8")

    prompt = render(PROMPT.read_text(encoding="utf-8"), spec=spec, mode=mode, pull_request=pull,
                    repository=os.environ.get("GITHUB_REPOSITORY", ""), result=result)
    command = ["copilot", "-p", prompt, "--no-ask-user", "--allow-all", "--deny-tool=shell(git push)",
               f"--model={os.environ.get('MODEL') or 'auto'}",
               "--secret-env-vars=COPILOT_GITHUB_TOKEN,GH_TOKEN", f"--share={out / 'session.md'}"]
    code = subprocess.run(command, check=False).returncode
    if code != 0:
        raise RuntimeError(f"Copilot CLI exited with code {code}.")

    outcome, reason = read_result(result, mode)
    commits, files = commits_between(base, "HEAD")
    if git("status", "--porcelain"):
        print("::warning::The agent left uncommitted changes; they are not published.")
    problems = outcome_problems(outcome, commits) + commit_problems(spec, commits, files)
    if problems:
        for problem in problems:
            print(f"::error::{problem}")
        return 1
    if outcome == "committed":
        git("bundle", "create", str(out / "agent.bundle"), "HEAD", f"^{base}")
    output(outcome=outcome)
    summary(f"### Spec Kit implement agent\n\n**{mode}** → `{outcome}`"
            + "".join(f"\n- {sha[:7]} {subject}" for sha, subject in commits)
            + (f"\n\n{reason}" if reason else ""))
    if outcome == "noop":
        print(f"::warning::The agent made no change: {reason}")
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
    commits, files = commits_between(base, tip)
    problems = outcome_problems("committed", commits) + commit_problems(spec, commits, files)
    if problems:
        for problem in problems:
            print(f"::error::{problem}")
        return 1
    head = git("rev-parse", "HEAD")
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
