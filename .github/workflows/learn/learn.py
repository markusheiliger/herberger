"""Compile the specs' learnings into the project's learnings next to the constitution.

  learn.py run       In the read-only agent job, on a checkout of the default branch: find the
                     specs/*/learnings.md files added or changed since the commit the project's
                     learnings were last compiled from, and run one Copilot CLI session
                     (prompt-learn.md) that folds them into .specify/memory/learnings.md as if-then
                     guidance for /speckit-clarify, /speckit-plan, /speckit-tasks and /speckit-analyze.
                     Checks that the session changed nothing else, records the compiled commit in the
                     file and saves it with `base` and `result.json` in $RUNNER_TEMP/speckit-learn for
                     upload. Outputs `changed`.
  learn.py publish   In the publish job, on a fresh checkout of the default branch: check the file in
                     AGENT_OUTPUT again, refuse when the project's learnings changed since `base`, and
                     commit and push it to the default branch with the job token.

The compiled commit is a `<!-- learned-through: <sha> -->` marker in the file. Each run compiles
everything between it and the default branch's head, so runs that concurrency replaced, or that
failed, are caught up by the next one. Without a marker, or with FULL=true, it compiles every spec's
learnings. Environment: MODEL, optional MAX_AI_CREDITS and FULL, DEFAULT_BRANCH, RUNNER_TEMP,
AGENT_OUTPUT, GITHUB_OUTPUT and GITHUB_STEP_SUMMARY. Standard library only.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "_shared"))
from copilot import copilot_command, validate_ai_credit_cap  # noqa: E402
from gitops import commit_and_push  # noqa: E402

TARGET = ".specify/memory/learnings.md"
TEMPLATE = Path(".specify/presets/learnings/templates/project-learnings-template.md")
SOURCE = re.compile(r"^specs/([^/]+)/learnings\.md$")
SPEC_DIR = re.compile(r"^\d{8}-\d{6}-([a-z0-9]+(?:-[a-z0-9]+)*)$")
WATERMARK = re.compile(r"<!-- learned-through: ([0-9a-f]{40}) -->")
SECTIONS = ("Clarify", "Plan", "Tasks", "Analyze")
OUTCOMES = ("updated", "unchanged")
# Guidance must stand without the spec it came from: no spec IDs or paths, task, requirement,
# success-criterion or open-decision IDs, or phase numbers.
SPEC_REFERENCES = (
    (re.compile(r"\b\d{8}-\d{6}\b"), "a spec ID"),
    (re.compile(r"\bspecs/"), "a spec path"),
    (re.compile(r"\bT\d{3,}\b"), "a task ID"),
    (re.compile(r"\b(?:FR|NFR|SC|US|OD)-?\d+\b"), "a requirement, success criterion or decision ID"),
    (re.compile(r"\bPhase \d+\b"), "a phase number"),
)
GUIDANCE = re.compile(r"^- \*\*If\*\* .+\*\*then\*\* ", re.DOTALL)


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


def watermark(text):
    match = WATERMARK.search(text or "")
    return match.group(1) if match else None


def set_watermark(text, sha):
    """Record `sha` as the compiled commit: replace the marker, or add it below the title."""
    marker = f"<!-- learned-through: {sha} -->"
    if WATERMARK.search(text):
        return WATERMARK.sub(marker, text, count=1)
    lines = text.split("\n")
    at = next((i + 1 for i, line in enumerate(lines) if line.startswith("# ")), 0)
    return "\n".join(lines[:at] + ["", marker] + lines[at:])


def is_ancestor(a, b):
    return subprocess.run(["git", "merge-base", "--is-ancestor", a, b], check=False,
                          capture_output=True).returncode == 0


def sources_since(since, head):
    """[(path, status)] of spec learnings added (`new`) or changed (`changed`) after `since`."""
    if since is None:
        paths = git("ls-tree", "-r", "--name-only", head, "--", "specs").splitlines()
        return [(path, "new") for path in paths if SOURCE.match(path)]
    found = []
    for line in git("diff", "--name-status", "--no-renames", "--diff-filter=AM", since, head,
                    "--", "specs").splitlines():
        status, _, path = line.partition("\t")
        if SOURCE.match(path):
            found.append((path, "new" if status == "A" else "changed"))
    return found


def spec_slugs(head):
    """The names of the specs (their directory name without the timestamp) that contain a hyphen;
    single words are too likely to be ordinary words."""
    slugs = set()
    for name in git("ls-tree", "-d", "--name-only", head, "specs/").splitlines():
        match = SPEC_DIR.match(name.rsplit("/", 1)[-1])
        if match and "-" in match.group(1):
            slugs.add(match.group(1))
    return slugs


def bullets(body):
    """Top-level list items of a section, each with its indented continuation lines."""
    items = []
    for line in body.split("\n"):
        if line.startswith("- "):
            items.append(line)
        elif items and line.startswith((" ", "\t")) and line.strip():
            items[-1] += " " + line.strip()
    return items


def content_problems(text, slugs=()):
    """Why `text` is not valid project learnings; empty when it is."""
    problems = []
    body = re.sub(r"<!--.*?-->", "", text, flags=re.DOTALL)
    headings = re.findall(r"^## (.+?)\s*$", body, re.MULTILINE)
    if tuple(headings) != SECTIONS:
        problems.append(f"The sections must be exactly {', '.join(f'`## {s}`' for s in SECTIONS)} in "
                        f"that order; found {', '.join(f'`## {h}`' for h in headings) or 'none'}.")
    parts = re.split(r"^## .*$", body, flags=re.MULTILINE)[1:]
    for heading, part in zip(headings, parts):
        for item in bullets(part):
            if not GUIDANCE.match(item):
                problems.append(f"`## {heading}` has an item that is not `- **If** <situation>, **then** "
                                f"<what the command does>`: {item[:120]}")
    for pattern, kind in SPEC_REFERENCES:
        match = pattern.search(body)
        if match:
            problems.append(f"The guidance contains {kind} (`{match.group(0)}`); it must not reference specs.")
    lowered = body.lower()
    for slug in sorted(slugs):
        if slug in lowered:
            problems.append(f"The guidance names the spec `{slug}`; it must not reference specs.")
    return problems


def changed_files():
    """Paths changed in the working tree, untracked files included."""
    return [line[3:].split(" -> ")[-1].strip('"')
            for line in git("status", "--porcelain", "--untracked-files=all").splitlines()]


def read_result(path):
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except FileNotFoundError:
        raise ValueError("The agent ended without writing its result file.") from None
    except ValueError as error:
        raise ValueError(f"The agent's result file is not valid JSON: {error}.") from None
    outcome = str(data.get("outcome") or "") if isinstance(data, dict) else ""
    if outcome not in OUTCOMES:
        raise ValueError(f"Outcome `{outcome}` is not one of {', '.join(OUTCOMES)}.")
    return outcome, str(data.get("reason") or "").strip()


def render(text, **values):
    for name, value in values.items():
        text = text.replace("{{" + name + "}}", str(value))
    left = sorted(set(re.findall(r"\{\{\s*([^}]*?)\s*\}\}", text)))
    if left:
        raise ValueError(f"The prompt has placeholders without a value: {', '.join(left)}.")
    return text


def source_list(sources, since, head):
    lines = []
    for path, status in sources:
        if status == "new":
            lines.append(f"- `{path}` (new: read all of it)")
        else:
            lines.append(f"- `{path}` (changed: read all of it; `git diff {since} {head} -- {path}` "
                         "shows what is new)")
    return "\n".join(lines)


def run():
    model, cap = os.environ.get("MODEL"), os.environ.get("MAX_AI_CREDITS")
    validate_ai_credit_cap(cap)
    out = Path(os.environ["RUNNER_TEMP"]) / "speckit-learn"
    out.mkdir(parents=True, exist_ok=True)
    head = git("rev-parse", "HEAD")
    target = Path(TARGET)
    before = target.read_text(encoding="utf-8") if target.exists() else ""
    since = None if os.environ.get("FULL") == "true" else watermark(before)
    if since and not is_ancestor(since, head):
        print(f"::warning::The compiled commit {since[:7]} is not on the default branch; compiling all "
              "spec learnings.")
        since = None
    sources = sources_since(since, head)
    if not sources:
        output(changed="false")
        summary(f"### Learn\n\nNo spec learnings changed since {since[:7] if since else 'the start'}.")
        return 0

    result = out / "result.json"
    result.unlink(missing_ok=True)
    text = render((HERE / "prompt-learn.md").read_text(encoding="utf-8"), target=TARGET,
                  template=TEMPLATE.as_posix(), sources=source_list(sources, since, head),
                  result=result.as_posix())
    code = subprocess.run(copilot_command(text, out / "session-learn.md", model, cap), check=False).returncode
    if code != 0:
        raise RuntimeError(f"Copilot CLI exited with code {code}.")
    outcome, reason = read_result(result)

    other = [path for path in changed_files() if path != TARGET]
    if other:
        for path in other:
            print(f"::error::The agent changed `{path}`; it may only change `{TARGET}`.")
        return 1
    after = (target if target.exists() else TEMPLATE).read_text(encoding="utf-8")
    after = set_watermark(after.replace("\r\n", "\n"), head)
    problems = content_problems(after, spec_slugs(head))
    if problems:
        for problem in problems:
            print(f"::error::{problem}")
        return 1
    (out / "learnings.md").write_text(after, encoding="utf-8", newline="\n")
    (out / "base").write_text(head, encoding="utf-8")
    result.write_text(json.dumps({"outcome": outcome, "reason": reason,
                                  "sources": [path for path, _ in sources]}), encoding="utf-8")
    output(changed="true")
    summary(f"### Learn\n\n**{outcome}** from {len(sources)} spec learnings"
            + "".join(f"\n- `{path}`" for path, _ in sources) + (f"\n\n{reason}" if reason else ""))
    return 0


def publish():
    out = Path(os.environ["AGENT_OUTPUT"])
    base = (out / "base").read_text(encoding="utf-8").strip()
    text = (out / "learnings.md").read_text(encoding="utf-8")
    data = json.loads((out / "result.json").read_text(encoding="utf-8"))
    branch = os.environ.get("DEFAULT_BRANCH") or "main"
    head = git("rev-parse", "HEAD")
    if not is_ancestor(base, head):
        raise RuntimeError(f"{base[:7]} is not on `{branch}`.")
    if watermark(text) != base:
        raise RuntimeError("The learnings do not record the commit they were compiled from.")
    problems = content_problems(text, spec_slugs(head))
    if problems:
        for problem in problems:
            print(f"::error::{problem}")
        return 1
    if git("diff", "--name-only", base, head, "--", TARGET):
        raise RuntimeError(f"`{TARGET}` changed on `{branch}` while the agent ran; the next run compiles again.")
    target = Path(TARGET)
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(text, encoding="utf-8", newline="\n")
    git("add", TARGET)
    sources = data.get("sources") or []
    message = (f"Learn from {len(sources)} spec learnings\n\n"
               + "".join(f"- {path}\n" for path in sources)
               + f"\nCompiled through {base}.")
    commit_and_push(branch, message)
    summary(f"### Learn\n\nPushed `{TARGET}` to `{branch}` ({data.get('outcome', '')}).")
    return 0


if __name__ == "__main__":
    commands = {"run": run, "publish": publish}
    if len(sys.argv) != 2 or sys.argv[1] not in commands:
        print(__doc__)
        sys.exit(2)
    sys.exit(commands[sys.argv[1]]())
