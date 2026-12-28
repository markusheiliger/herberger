"""`/issue [note]`: create the tracking issue that the latest stop comment previews.

A stop comment whose suggested `/retry` note tracks deferred work in `#<issue>` carries the agent's
tracking issue between hidden markers. `/issue` creates it (the optional note is added as a
`## Maintainer note` section) and hands its number to a `/retry` on a later line of the same
comment, which replaces `#<issue>` with it. Without a following `/retry`, the reply suggests one.
Repeating `/issue` for the same stop comment returns the issue it already created.
"""

import re

from github import command_block

PREVIEW = re.compile(r"<!-- speckit-issue-title: (.*?) -->\s*<!-- speckit-retry: (.*?) -->\s*"
                     r"<!-- speckit-issue-body -->\n(.*?)\n<!-- /speckit-issue-body -->", re.DOTALL)
PLACEHOLDER = re.compile(r"#<[^<>]+>")
MAX_NOTE = 1000


def created_marker(comment_id):
    return f"<!-- speckit-issue-created: {comment_id} "


def handle(context, text):
    github = context.github
    comments = github.paginate(f"issues/{context.pull['number']}/comments?per_page=100")
    preview = next(((c, m) for c in reversed(comments) if (c.get("user") or {}).get("type") == "Bot"
                    and (m := PREVIEW.search(c.get("body") or ""))), None)
    if not preview:
        context.reply("No stop comment on this pull request previews a tracking issue. Create the issue "
                      "yourself and put its number in your `/retry` note.")
        return
    stop, match = preview
    title, retry, body = match.group(1).strip(), match.group(2).strip(), match.group(3).strip()
    marker = created_marker(stop["id"])
    existing = next((c for c in comments if (c.get("body") or "").startswith(marker)), None)
    if existing:
        context.issue_number = int(re.match(re.escape(marker) + r"#(\d+)", existing["body"]).group(1))
        context.reply(f"{marker}#{context.issue_number} -->\nThe tracking issue already exists: "
                      f"#{context.issue_number}." + suggest(context, retry))
        return
    note = " ".join((text or "").split())
    if len(note) > MAX_NOTE:
        context.reply(f"The note is {len(note)} characters long; keep it under {MAX_NOTE} and try again.")
        return
    if note:
        body += f"\n\n## Maintainer note\n\n{note}"
    created = github.request("POST", "issues", {"title": title, "body": body})[0] or {}
    context.issue_number = created.get("number")
    context.reply(f"{marker}#{context.issue_number} -->\nCreated the tracking issue #{context.issue_number}."
                  + suggest(context, retry))


def suggest(context, retry):
    """The ready-to-paste `/retry`, unless one follows `/issue` in the same comment."""
    if "/retry" in context.following or not retry:
        return ""
    return (" Continue with:\n\n"
            + command_block("/retry " + PLACEHOLDER.sub(f"#{context.issue_number}", retry)))
