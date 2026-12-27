"""Route Spec Kit slash commands in pull request comments to their handlers.

A command is the first word of a comment. Each command lists the events it accepts:

  /retry         pull request conversation comment (issue_comment)                         -> retry.py

Review findings need no command: the Review workflow turns unresolved review threads into tasks.

Comments are handled only on open pull requests from a `specs/<spec-id>` branch of this repository,
and only from authors with write access. Other words starting with `/` are ignored. A handled
command gets an 👀 reaction and a reply. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_NAME, GITHUB_EVENT_PATH, DEFAULT_BRANCH.
"""

import json
import os
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "_shared"))
sys.path.insert(0, str(HERE))
import retry  # noqa: E402
from github import from_env, summary  # noqa: E402

COMMANDS = {
    "/retry": {"events": ["issue_comment"], "handler": retry.handle},
}
WRITERS = ("admin", "maintain", "write")


def parse(body):
    """Return (command, argument text) for a comment body, or (None, None)."""
    parts = (body or "").strip().split(maxsplit=1)
    if not parts or not parts[0].startswith("/"):
        return None, None
    return parts[0].lower(), parts[1].strip() if len(parts) > 1 else ""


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
    command, argument = parse(event.get("comment", {}).get("body"))
    if command not in COMMANDS or event_name not in COMMANDS[command]["events"]:
        print(f"Not a Spec Kit command for `{event_name}`; ignored.")
        return 0
    github = from_env(agent="speckit-commands")
    pull = pull_for(github, event)
    if not pull or not pull["head"]["ref"].startswith("specs/") or \
            pull["head"]["repo"]["full_name"] != github.repository:
        print("Not a spec pull request; ignored.")
        return 0
    context = Context(github, event_name, event, pull)
    permission = github.get(f"collaborators/{context.author}/permission").get("permission")
    if permission not in WRITERS:
        print(f"@{context.author} has `{permission}` access; `{command}` needs write access. Ignored.")
        return 0
    context.react()
    if pull.get("state") != "open":
        context.reply(f"This pull request is closed; `{command}` did nothing.")
    else:
        try:
            COMMANDS[command]["handler"](context, argument)
        except Exception as error:  # report any failure on the pull request, then fail the run
            context.reply(f"`{command}` failed: {error}")
            summary(f"Commands {command}", context.lines)
            raise
    summary(f"Commands {command}", context.lines)
    return 0


if __name__ == "__main__":
    sys.exit(main())
