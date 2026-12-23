"""Act on a Copilot review of a spec pull request; Copilot reviews before people do.

The Spec Kit implement workflow requests only Copilot when a spec is implemented. When Copilot
submits its review:

- With findings, a comment lists one `/task <finding> (<link>)` line per finding in a copyable
  block. People copy the lines worth fixing into a new comment, and the Spec Kit commands workflow
  adds them as tasks; implementation then requests Copilot again. The comment also links an
  interactive Copilot app session (prompt-triage.md) that explains why each `/task` line was
  suggested, lets the user accept or decline it, and once the user confirms posts the accepted lines
  as one comment and the declined ones with the user's reasons as another, so the pull request keeps
  every decision. No person is requested.
- Without findings, the human assignees of the spec's issue are requested. This is the only place
  that requests people.

Only open pull requests from a `specs/<spec-id>` branch of this repository are handled.
Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_PATH.
"""

import json
import os
import re
import sys
from pathlib import Path
from urllib.parse import quote, urlencode

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
from github import COPILOT_LOGINS, assignees, command_block, comment_text, from_env, summary  # noqa: E402

MAX_FINDING = 160
PROMPTS = Path(__file__).resolve().parent
LAUNCHER = "https://github.com/copilot/app/launch?open="
TASKS_SLOT = "\0tasks\0"


def finding_line(comment):
    """`/task <first sentence> (<link>)` for a Copilot review comment."""
    text = comment_text(comment.get("body"))
    sentence = re.split(r"(?<=[.!?])\s+", text, maxsplit=1)[0]
    if len(sentence) > MAX_FINDING:
        sentence = sentence[:MAX_FINDING - 1].rstrip() + "…"
    return f"/task {sentence} ({comment['html_url']})"


def names(logins):
    return ", ".join(f"`{login}`" for login in logins)


def render(template, **values):
    """Replace `{{name}}` placeholders; every placeholder must have a value."""
    for name, value in values.items():
        template = template.replace("{{" + name + "}}", str(value))
    left = sorted(set(re.findall(r"\{\{\s*([^}]*?)\s*\}\}", template)))
    if left:
        raise ValueError(f"The prompt has placeholders without a value: {', '.join(left)}.")
    return template


def triage_link(repository, pull, spec, review, lines):
    """Copilot app launcher URL for an interactive session that walks the user through the `/task` lines."""
    template = (PROMPTS / "prompt-triage.md").read_text(encoding="utf-8").replace("{{tasks}}", TASKS_SLOT)
    prompt = render(template, repository=repository, pull=pull, spec=spec,
                    review_url=review["html_url"]).replace(TASKS_SLOT, "\n".join(lines))
    app_link = "ghapp://session/new?" + urlencode(
        {"repo": repository, "pr": pull, "mode": "interactive", "prompt": prompt.strip()}, quote_via=quote)
    return LAUNCHER + quote(app_link, safe="")


def findings_message(spec, lines, link):
    count = f"{len(lines)} finding" + ("" if len(lines) == 1 else "s")
    return (f"Copilot's review has {count}. Copy the lines worth fixing into a new comment on this pull "
            f"request: each `/task` line becomes a task in `specs/{spec}/tasks.md`, implementation "
            "continues and Copilot reviews again. To keep a finding's full text, reply `/task` under it "
            "instead. To record why you skip a finding, reply to it with the reason.\n\n"
            + command_block("\n".join(lines))
            + f"\n\nOr [triage these lines in the Copilot app]({link}): an interactive session explains why "
            "each line was suggested and you accept or decline it. After you confirm, it posts the accepted "
            "lines as one comment and the declined ones with your reasons as another.\n\n"
            "To skip the findings and ask the assignees to review, say why in a new comment:\n\n"
            + command_block("/handover <why the findings need no work>")
            + "\n\nOtherwise the assignees are asked to review once a Copilot review has no findings.")


def handle(github, event, log):
    review, pull = event["review"], event["pull_request"]
    if review["user"]["login"] not in COPILOT_LOGINS:
        return log(f"Review by `{review['user']['login']}` is not from Copilot; ignored.")
    branch = pull["head"]["ref"]
    if not branch.startswith("specs/") or pull["head"]["repo"]["full_name"] != github.repository \
            or pull.get("state") != "open":
        return log("Not an open spec pull request; ignored.")
    spec, number = branch[len("specs/"):], pull["number"]
    comments = github.paginate(f"pulls/{number}/reviews/{review['id']}/comments?per_page=100")
    findings = [c for c in comments if not c.get("in_reply_to_id")]
    if findings:
        lines = [finding_line(c) for c in findings]
        link = triage_link(github.repository, number, spec, review, lines)
        github.comment(number, findings_message(spec, lines, link))
        return log(f"Listed {len(findings)} Copilot findings as `/task` lines; the assignees wait.")
    humans = assignees(github.spec_issues().get(spec))
    requested = github.request_reviews(number, humans, log)
    if requested:
        github.comment(number, f"Copilot's review has no findings; requested a review from {names(requested)}.")
    else:
        github.comment(number, "Copilot's review has no findings. Request a reviewer: the spec's issue has "
                               "no assignees, or they could not be requested.")
    return None


def main():
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    lines = []

    def log(message):
        print(message)
        lines.append(message)

    handle(from_env(agent="speckit-review"), event, log)
    summary("Spec Kit review", lines)
    return 0


if __name__ == "__main__":
    sys.exit(main())
