"""Items a reviewer settles before a spec pull request merges, and the thread commands that settle them.

The Implement workflow opens one review thread per item: each open spec decision in learnings.md
(`decision OD1`) and each `needs human verification` row in ledger.md (`check SC-002`). Converge
writes a recommended command for each: `- **Recommended**: `<command>`` in the decision's entry, and
`- **<ID>**: `<command>`` under ledger.md's `## Human verification`. The reviewer replies in the
thread with a command, which says how the item is settled, and resolves the thread, which says it is
done; the Review workflow applies it when the review is submitted. No command edits spec.md, the
plan artifacts or an existing task, so none makes the spec stale.
"""

import re

from github import command_block, item_marker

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
            + f"\n\n**Recommended:** reply with this command, then resolve the thread; `{name}` "
            + f"{COMMANDS[kind][name]}{placeholder}\n\n{command_block(recommended)}\n\n"
            + f"<details><summary>Other commands</summary>\n\n{others}\n\n</details>")
