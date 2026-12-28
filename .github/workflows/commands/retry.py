"""`/retry [note]`: continue a stopped GitHub implementation.

Only when the spec's issue is `speckit:status:failed`: sets it back to implementing, turns the pull
request back into a draft (Implement only works on drafts) and dispatches the Implement workflow with
a fresh fix-task budget. The optional note is the maintainer's decision for the work that stopped
(for example how to finish a task whose cause could not be found); every agent session reads it
until the next task phase is done. When `/issue` on an earlier line of the same comment created a
tracking issue, its number replaces the note's `#<...>` placeholder.
"""

import re

from github import STATUS_PREFIX, label_names

FAILED, IMPLEMENTING = STATUS_PREFIX + "failed", STATUS_PREFIX + "implementing"
MAX_NOTE = 1000
PLACEHOLDER = re.compile(r"#<[^<>]+>")


def handle(context, text):
    github = context.github
    issue = github.spec_issues().get(context.spec)
    labels = label_names(issue) if issue else []
    if FAILED not in labels:
        state = "running" if IMPLEMENTING in labels else "not running on GitHub"
        context.reply(f"Nothing to retry: implementation is {state}.")
        return
    note = " ".join((text or "").split())
    created = getattr(context, "issue_number", None)
    if created:
        note = PLACEHOLDER.sub(f"#{created}", note)
    if PLACEHOLDER.search(note):
        context.reply("Your note still has a `#<...>` placeholder. Put `/issue` on the line above "
                      "`/retry` to create the tracking issue, or replace it with an issue number.")
        return
    if len(note) > MAX_NOTE:
        context.reply(f"The note is {len(note)} characters long; keep it under {MAX_NOTE} and retry.")
        return
    github.set_labels(issue["number"], [l for l in labels if l != FAILED] + [IMPLEMENTING])
    pull = context.pull
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    github.dispatch("implement.yml", context.default_branch,
                    {"issue": issue["number"], "branch": context.branch,
                     "reason": f"/retry by @{context.author}",
                     "fix_round": 0, "proof_round": 0, "note": note})
    context.reply(f"Retrying: implementation of #{issue['number']} continues"
                  + (" and follows your note." if note else "."))
