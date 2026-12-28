"""`/issue <title>`: create a tracking issue, with the lines below the title as its body.

A stop comment whose suggested `/retry` note tracks deferred work in `#<issue>` puts the agent's
tracking issue into a ready-to-paste `/issue` command, so the maintainer sees and can edit the exact
title and body, which later serve as input for `/speckit-specify #<number>`. The new issue's number
goes to a `/retry` on a later line of the same comment, which replaces `#<issue>` with it. Posting
the same `/issue` again reuses the open issue with the same title and body; an edited title or body
creates a new issue.
"""

MAX_TITLE = 256


def handle(context, text):
    title, _, body = (text or "").partition("\n")
    title, body = " ".join(title.split()), body.strip("\n").rstrip()
    if not title:
        context.reply("`/issue` needs a title on its line; the lines below it become the issue body.")
        return
    if len(title) > MAX_TITLE:
        context.reply(f"The title is {len(title)} characters long; keep it under {MAX_TITLE} and try again.")
        return
    github = context.github
    existing = next((i for i in github.paginate("issues?state=open&per_page=100")
                     if not i.get("pull_request") and i.get("title", "").strip() == title
                     and normalized(i.get("body")) == normalized(body)), None)
    if existing:
        context.issue_number = existing["number"]
        context.reply(f"The tracking issue already exists: #{existing['number']}." + hint(context))
        return
    created = github.request("POST", "issues", {"title": title, "body": body})[0] or {}
    context.issue_number = created.get("number")
    context.reply(f"Created the tracking issue #{context.issue_number}." + hint(context))


def normalized(body):
    """A body as GitHub may return it (CRLF line ends, trailing blanks) compares equal to the posted one."""
    return "\n".join(line.rstrip() for line in (body or "").replace("\r\n", "\n").split("\n")).strip("\n")


def hint(context):
    if "/retry" in context.following:
        return ""
    return f" Use `#{context.issue_number}` in your `/retry` note."
