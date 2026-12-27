"""The review gate of a spec pull request, as commit statuses on its head. Standard library only.

`speckit/tested` is set by the Implement workflow's review step on the commit it marks ready, after
Build passed. `speckit/review-gate` is the status a ruleset on the default branch requires. It
succeeds only when the pull request is ready for review, its head carries `speckit/tested`, Copilot
reviewed the head and a human assignee of the spec's issue approved the head. Any push moves the head
and leaves both statuses behind, so the gate holds again. Pull requests from other branches pass.
"""

from github import COPILOT_LOGINS, assignees

TESTED, GATE = "speckit/tested", "speckit/review-gate"


def spec_of(github, pull):
    branch = pull["head"]["ref"]
    if branch.startswith("specs/") and pull["head"]["repo"]["full_name"] == github.repository:
        return branch[len("specs/"):]
    return None


def evaluate(github, pull):
    """Return (state, description) of the gate for the pull request's head."""
    spec = spec_of(github, pull)
    if not spec:
        return "success", "Not a spec pull request."
    if pull.get("draft"):
        return "pending", "Implementation is running: the pull request is a draft."
    head = pull["head"]["sha"]
    statuses = github.get(f"commits/{head}/status").get("statuses") or []
    if not any(s.get("context") == TESTED and s.get("state") == "success" for s in statuses):
        return "failure", "Build has not passed on this commit; implementation must test it."
    reviews = [r for r in github.paginate(f"pulls/{pull['number']}/reviews?per_page=100")
               if r.get("commit_id") == head]
    if not any(r["user"]["login"] in COPILOT_LOGINS for r in reviews):
        return "pending", "Waiting for Copilot's review of this commit."
    humans = set(assignees(github.spec_issues().get(spec)))
    latest = {}
    for r in reviews:
        if r["user"]["login"] in humans and r.get("state") in ("APPROVED", "CHANGES_REQUESTED"):
            latest[r["user"]["login"]] = r["state"]
    if "APPROVED" not in latest.values():
        return "pending", "Waiting for an assignee of the spec's issue to approve this commit."
    return "success", "Tested, reviewed by Copilot and approved by an assignee."


def set_status(github, sha, context, state, description, url=None):
    data = {"state": state, "context": context, "description": description[:140]}
    if url:
        data["target_url"] = url
    github.request("POST", f"statuses/{sha}", data)


def update(github, pull, url=None):
    """Evaluate the gate and set it on the pull request's head; returns (state, description)."""
    state, description = evaluate(github, pull)
    set_status(github, pull["head"]["sha"], GATE, state, description, url)
    return state, description
