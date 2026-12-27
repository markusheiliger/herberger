"""`/retry`: continue a stopped GitHub implementation.

Only when the spec's issue is `speckit:status:failed`: sets it back to implementing, turns the pull
request back into a draft (Implement only works on drafts) and dispatches the Implement workflow with
a fresh fix-task budget.
"""

from github import STATUS_PREFIX, label_names

FAILED, IMPLEMENTING = STATUS_PREFIX + "failed", STATUS_PREFIX + "implementing"


def handle(context, _text):
    github = context.github
    issue = github.spec_issues().get(context.spec)
    labels = label_names(issue) if issue else []
    if FAILED not in labels:
        state = "running" if IMPLEMENTING in labels else "not running on GitHub"
        context.reply(f"Nothing to retry: implementation is {state}.")
        return
    github.set_labels(issue["number"], [l for l in labels if l != FAILED] + [IMPLEMENTING])
    pull = context.pull
    if not pull.get("draft"):
        github.set_draft(pull["node_id"], True)
    github.dispatch("implement.yml", context.default_branch,
                    {"issue": issue["number"], "branch": context.branch,
                     "reason": f"/retry by @{context.author}",
                     "fix_round": 0, "proof_round": 0})
    context.reply(f"Retrying: implementation of #{issue['number']} continues.")
