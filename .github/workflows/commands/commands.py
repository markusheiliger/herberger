"""Route Spec Kit slash commands in pull request comments to their handlers.

Every line of a comment that starts with one of the commands below begins a command; the lines
after it, up to the next command line, belong to its argument as written (blank lines and
indentation kept, so an argument can carry Markdown). Separate commands with a blank line for
readability. Text before the first command is plain comment text, and lines starting with any other
`/word` are argument text. Commands run in order and stop at the first failure. Each command lists
the events it accepts:

  /issue <title>  pull request conversation comment (issue_comment)                        -> issue.py
                  the lines below the title are the issue body
  /retry [note]   pull request conversation comment (issue_comment)                        -> retry.py

`/issue` followed by `/retry` in one comment creates the tracking issue a stop comment suggests and
continues with its number in place of the note's `#<issue>` placeholder.

Review findings need no command here: the Review workflow turns unresolved review threads into tasks, and
applies the item commands (`/answer`, `/task`, `/issue`, `/confirm`, `/defer`) of resolved threads of open spec
decisions and human checks when a review is submitted.

Comments are handled only on open pull requests from a `specs/<spec-id>` branch of this repository,
and only from authors with write access. A comment with a command gets an 👀 reaction and a reply
per command. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_NAME, GITHUB_EVENT_PATH, DEFAULT_BRANCH.
"""

import json
import os
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "_shared"))
sys.path.insert(0, str(HERE))
import issue  # noqa: E402
import retry  # noqa: E402
from github import from_env, summary  # noqa: E402

COMMANDS = {
    "/issue": {"events": ["issue_comment"], "handler": issue.handle},
    "/retry": {"events": ["issue_comment"], "handler": retry.handle},
}
WRITERS = ("admin", "maintain", "write")
COMMAND_LINE = re.compile(r"^[ \t]*(/[A-Za-z][\w-]*)(?:[ \t]+(.*))?$")


def parse(body):
    """Return [(command, argument text)] for each command line of a comment body, in order. An
    argument is the rest of its command line plus the following lines as written, trimmed of
    surrounding blank lines."""
    found = []
    for line in (body or "").splitlines():
        match = COMMAND_LINE.match(line)
        if match and match.group(1).lower() in COMMANDS:
            found.append((match.group(1).lower(), [(match.group(2) or "").strip()]))
        elif found:
            found[-1][1].append(line.rstrip())
    return [(command, "\n".join(lines).strip("\n").strip()) for command, lines in found]


class Context:
    """The comment being handled and how to answer it."""

    def __init__(self, github, event_name, event, pull):
        self.github, self.event_name, self.event, self.pull = github, event_name, event, pull
        self.comment = event["comment"]
        self.author = self.comment["user"]["login"]
        self.branch = pull["head"]["ref"]
        self.spec = self.branch[len("specs/"):]
        self.default_branch = os.environ.get("DEFAULT_BRANCH", "main")
        self.lines = []
        self.following = []  # commands after the running one in the same comment
        self.issue_number = None  # set by /issue for a later /retry

    def log(self, message):
        print(message)
        self.lines.append(message)

    def react(self, content="eyes"):
        self.github.request("POST", f"issues/comments/{self.comment['id']}/reactions", {"content": content})

    def reply(self, body):
        self.github.comment(self.pull["number"], body)
        self.log(body)


def pull_for(github, event):
    if event.get("issue", {}).get("pull_request"):
        return github.get(f"pulls/{event['issue']['number']}")
    return None


def main():
    event_name = os.environ.get("GITHUB_EVENT_NAME", "")
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    found = [(command, argument) for command, argument in parse(event.get("comment", {}).get("body"))
             if command in COMMANDS and event_name in COMMANDS[command]["events"]]
    if not found:
        print(f"No Spec Kit command for `{event_name}`; ignored.")
        return 0
    names = " ".join(command for command, _ in found)
    github = from_env(agent="speckit-commands")
    pull = pull_for(github, event)
    if not pull or not pull["head"]["ref"].startswith("specs/") or \
            pull["head"]["repo"]["full_name"] != github.repository:
        print("Not a spec pull request; ignored.")
        return 0
    context = Context(github, event_name, event, pull)
    permission = github.get(f"collaborators/{context.author}/permission").get("permission")
    if permission not in WRITERS:
        print(f"@{context.author} has `{permission}` access; `{names}` needs write access. Ignored.")
        return 0
    context.react()
    if pull.get("state") != "open":
        context.reply(f"This pull request is closed; `{names}` did nothing.")
    else:
        for index, (command, argument) in enumerate(found):
            context.following = [name for name, _ in found[index + 1:]]
            try:
                COMMANDS[command]["handler"](context, argument)
            except Exception as error:  # report any failure on the pull request, then fail the run
                skipped = f" Skipped: `{' '.join(context.following)}`." if context.following else ""
                context.reply(f"`{command}` failed: {error}{skipped}")
                summary(f"Commands {names}", context.lines)
                raise
    summary(f"Commands {names}", context.lines)
    return 0


if __name__ == "__main__":
    sys.exit(main())
