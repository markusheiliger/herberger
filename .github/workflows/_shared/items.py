"""Items a reviewer settles before a spec pull request merges, and the thread commands that settle them.

The Implement workflow opens one review thread per item: each open spec decision in learnings.md
(`decision OD1`) and each `needs human verification` row in ledger.md (`check SC-002`). Converge
writes a recommended command for each: `- **Recommended**: `<command>`` in the decision's entry, and
`- **<ID>**: `<command>`` under ledger.md's `## Human verification`. The reviewer replies in the
thread with a command, which says how the item is settled, and resolves the thread, which says it is
done; the Review workflow applies it when the review is submitted. No command edits spec.md, the
plan artifacts or an existing task, so none makes the spec stale.

Items are settled before the code review: while any is open, the pull request stays a draft with the
`speckit:handoff` label, and only once none is left is the spec marked Implemented, the pull request
made ready for review and Copilot requested (`start_code_review`).
"""

import re
import subprocess
import sys
from pathlib import Path

from github import COPILOT_REVIEWER, HANDOFF_LABEL, command_block, item_marker
from gitops import commit_and_push

SPECS_SCRIPT = Path(__file__).resolve().parents[3] / "extensions" / "herberger" / "scripts" / "specs.py"


HANDOFF_HEADING = "Decisions before code review"


def handoff_marker(spec):
    """Starts the pull request comment that lists the items to settle."""
    return f"<!-- speckit-handoff: {spec} -->"

COMMANDS = {
    "decision": {
        "/answer": "records your answer under the decision in `learnings.md`; nothing else changes.",
        "/task": "appends a Review fixes task that changes code or tests (never a spec document) and records "
                 "it as the answer.",
        "/issue": "creates a follow-up spec issue (title on the command line, the lines below as its body, with "
                  "a `## Spec input` section for `/speckit-specify`) and records it as the answer. Use it when "
                  "the answer changes what `spec.md` or a design document states.",
    },
    "check": {
        "/confirm": "records that you carried out the check: the ledger row becomes `confirmed by reviewer`, "
                    "with your text as its evidence.",
        "/defer": "records that it is checked later (for example in a release qualification run): the ledger "
                  "row becomes `deferred by reviewer`, with your reason.",
        "/task": "appends a Review fixes task, for example an automated check; converge assesses the item again "
                 "once it is done.",
    },
}
PLACEHOLDER = {
    "/answer": "/answer <your answer>",
    "/task": "/task <the code or test change>",
    "/issue": "/issue <title of the follow-up spec>",
    "/confirm": "/confirm <what you checked, how and the result>",
    "/defer": "/defer <why and when it is checked>",
}
ISSUE_BODY = "## Spec input\n\n<what the follow-up spec must state instead, and why>"
RESULTS = {"/confirm": "confirmed by reviewer", "/defer": "deferred by reviewer"}
COMMAND_LINE = re.compile(r"^[ \t]*(/[A-Za-z][\w-]*)(?:[ \t]+(.*))?$")
FENCE_LINE = re.compile(r"^[ \t]*(```+|~~~+)")
RECOMMENDED = re.compile(r"`(/[a-z]+\b[^`]*)`")
LATER = re.compile(r"release qualification|per deployment|deployment-specific|production", re.IGNORECASE)


def parse(kind, body):
    """(command, argument) of the first item command in a reply, or None; ("", command) for a command the
    item does not accept. The argument is the rest of the command line plus the lines below it."""
    lines = [line for line in (body or "").splitlines() if not FENCE_LINE.match(line)]
    for index, line in enumerate(lines):
        match = COMMAND_LINE.match(line)
        if not match:
            continue
        command = match.group(1).lower()
        if command in COMMANDS[kind]:
            argument = "\n".join([(match.group(2) or "").strip()] + [l.rstrip() for l in lines[index + 1:]])
            return command, argument.strip()
        if any(command in commands for commands in COMMANDS.values()):
            return "", command
    return None


def section(text, title):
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


def unsettled(spec):
    """(open decisions, human checks) still to settle in the checked-out `specs/<spec>`."""
    folder = Path("specs") / spec
    read = lambda name: (folder / name).read_text(encoding="utf-8") if (folder / name).exists() else ""
    return open_decisions(read("learnings.md")), human_checks(read("ledger.md"))


def mark_implemented(spec, branch):
    """Set the checked-out spec's status to Implemented and push it, unless it already is."""
    subprocess.run([sys.executable, str(SPECS_SCRIPT), "status", f"specs/{spec}", "Implemented"], check=True)
    if subprocess.run(["git", "status", "--porcelain", "--untracked-files=no"], capture_output=True, text=True,
                      check=True).stdout.strip():
        commit_and_push(branch, "Mark Implemented", spec=spec)


def request_copilot(github, number, log=print):
    """Request only Copilot; the Review workflow requests the assignees once Copilot has reviewed."""
    if github.request_reviews(number, [COPILOT_REVIEWER], log):
        return "Copilot reviews it first; the assignees are asked to review once Copilot has reviewed."
    return ("Copilot could not be requested; request it from the pull request's Reviewers menu. The "
            "assignees are asked to review once Copilot has reviewed.")


def start_code_review(github, pull, issue, why, log=print):
    """Mark the spec pull request `pull` ({number, node_id, draft}) ready for review, drop the handoff
    label, request Copilot and tell the spec's issue `why`. The spec is already Implemented."""
    if pull.get("draft"):
        github.set_draft(pull["node_id"], False)
    github.remove_label(pull["number"], HANDOFF_LABEL)
    reviews = request_copilot(github, pull["number"], log)
    github.comment(issue, f"{why} The pull request is ready for review. {reviews} It merges once an assignee "
                          "approves after Copilot's review. To add tasks, leave review comments and submit "
                          "**Request changes**: every unresolved review thread becomes a task.")


def check_recommendations(ledger):
    """{ID: command} from the `## Human verification` section of ledger.md."""
    found = {}
    for line in section(ledger, "Human verification").splitlines():
        match = re.match(r"\s*-\s+\*\*(.+?)\*\*:\s*(.*)$", line)
        command = RECOMMENDED.search(match.group(2)) if match else None
        if command:
            found[match.group(1).strip()] = command.group(1).strip()
    return found


def recommend(kind, written, evidence=""):
    """The recommended command: the one converge wrote when the item accepts it, otherwise a placeholder
    (for a check, `/defer` when its evidence says it can only be checked later, else `/confirm`)."""
    if written and written.split()[0].lower() in COMMANDS[kind]:
        command = written
    elif kind == "decision":
        command = PLACEHOLDER["/answer"]
    else:
        command = PLACEHOLDER["/defer" if LATER.search(evidence or "") else "/confirm"]
    if command.split()[0].lower() == "/issue" and "\n" not in command:
        command += "\n" + ISSUE_BODY
    return command


def thread_body(kind, item_id, heading, details, recommended):
    """The first comment of an item's review thread: the item, the recommended reply and the others."""
    name = recommended.split()[0].lower()
    others = "\n".join(f"- `{PLACEHOLDER[c]}`: {text}" for c, text in COMMANDS[kind].items() if c != name)
    placeholder = " Replace each `<...>` placeholder first." if re.search(r"<[^<>\n]+>", recommended) else ""
    return (f"{item_marker(kind, item_id)}\n{heading}" + (f"\n\n{details}" if details else "")
            + f"\n\n**Recommended:** reply with this command, resolve the thread, then submit a **Comment** "
            + f"review to apply it; `{name}` "
            + f"{COMMANDS[kind][name]}{placeholder}\n\n{command_block(recommended)}\n\n"
            + f"<details><summary>Other commands</summary>\n\n{others}\n\n</details>")
