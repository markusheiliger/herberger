"""Start GitHub implementation for ready, unblocked specs.

A spec issue is a candidate when it is open and labeled `speckit:spec`, `speckit:implement:github`
and `speckit:status:ready`, and every issue it is blocked by is closed as completed. Candidates
start lowest issue number first while fewer than SPECKIT_MAX_IN_FLIGHT issues are
`speckit:status:implementing`. Starting one means: swap the status label to implementing, create
the branch `specs/<spec-id>` with an empty commit, open a draft pull request that closes the issue
and is assigned to the issue's assignees, and dispatch the Spec Kit implement workflow on the
default branch with the spec branch as an input. When a step fails, the label goes back to ready
and the issue gets a comment. An implementing issue
whose pull request was closed without merging goes back to ready and loses
`speckit:implement:github`, which frees its slot.

Does nothing when the implement workflow does not exist on the default branch.
Standard library only. Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, SPECKIT_MAX_IN_FLIGHT.
Usage: orchestrate.py [--dry-run]
"""

import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
from github import (IMPLEMENT_GITHUB, IMPLEMENT_LOCAL, MARKER, SPEC_LABEL, STATUS_PREFIX,  # noqa: E402
                    command_block, from_env, label_names, summary)

IMPLEMENT_WORKFLOW = "speckit-implement.yml"
READY, IMPLEMENTING = STATUS_PREFIX + "ready", STATUS_PREFIX + "implementing"


def is_candidate(issue):
    labels = label_names(issue)
    return (issue.get("state") == "open" and READY in labels and IMPLEMENT_GITHUB in labels
            and IMPLEMENT_LOCAL not in labels and MARKER.search(issue.get("body") or ""))


def unblocked(github, number):
    blockers = github.paginate(f"issues/{number}/dependencies/blocked_by?per_page=100")
    return all(b.get("state") == "closed" and b.get("state_reason") == "completed" for b in blockers), blockers


def plan(issues, max_in_flight):
    """Return (open slots, candidates in start order)."""
    in_flight = sum(1 for i in issues if i.get("state") == "open" and IMPLEMENTING in label_names(i))
    return max(0, max_in_flight - in_flight), sorted((i for i in issues if is_candidate(i)),
                                                     key=lambda i: i["number"])


def release_abandoned(github, issues, log):
    """Set implementing issues whose pull request was closed without merging back to ready.

    `speckit:implement:github` is removed too, so the spec does not restart until someone adds it
    again. Returns the issues with their labels updated.
    """
    owner = github.repository.split("/")[0]
    for issue in issues:
        labels = label_names(issue)
        marker = MARKER.search(issue.get("body") or "")
        if IMPLEMENTING not in labels or not marker:
            continue
        pulls = github.get(f"pulls?head={owner}:specs/{marker.group(1)}&state=all&sort=created&direction=desc")
        if not pulls or pulls[0].get("state") != "closed" or pulls[0].get("merged_at"):
            continue
        labels = [l for l in labels if l not in (IMPLEMENTING, IMPLEMENT_GITHUB)] + [READY]
        github.set_labels(issue["number"], labels)
        github.comment(issue["number"], f"#{pulls[0]['number']} was closed without merging, so implementation on "
                                        f"GitHub stopped and the issue is `{READY}` again. Add "
                                        f"`{IMPLEMENT_GITHUB}` to start over.")
        issue["labels"] = [{"name": l} for l in labels]
        log(f"#{issue['number']}: released, #{pulls[0]['number']} was closed without merging.")
    return issues


def ensure_branch(github, branch, base, spec_id):
    if github.get(f"git/ref/heads/{branch}", accept_missing=True):
        return False
    head = github.get(f"git/ref/heads/{base}")["object"]["sha"]
    tree = github.get(f"git/commits/{head}")["tree"]["sha"]
    commit, _ = github.request("POST", "git/commits", {"message": f"Start implementing {spec_id}",
                                                      "tree": tree, "parents": [head]})
    github.request("POST", "git/refs", {"ref": f"refs/heads/{branch}", "sha": commit.get("sha")})
    return True


def ensure_pull_request(github, issue, spec_id, branch, base):
    owner = github.repository.split("/")[0]
    existing = github.get(f"pulls?head={owner}:{branch}&state=open")
    if existing:
        return existing[0]
    tree = f"../blob/{branch}/specs/{spec_id}"
    body = (f"Closes #{issue['number']}\n\nImplements [`specs/{spec_id}`](../tree/{branch}/specs/{spec_id}): "
            f"[spec]({tree}/spec.md), [plan]({tree}/plan.md) and [tasks]({tree}/tasks.md). "
            "The Spec Kit implement workflow implements one task phase per run and marks this pull "
            "request ready for review once every task is done, converge finds no gaps and the full "
            "build and test suite passes. Copilot reviews it against the spec first; the assignees "
            "are asked once a Copilot review has no findings.\n\nTo add tasks, comment on the pull "
            "request with one line per task:\n\n" + command_block("/task <what to change>"))
    pull, _ = github.request("POST", "pulls", {"title": issue["title"], "head": branch, "base": base,
                                               "body": body, "draft": True})
    return pull


def start(github, issue, base, log):
    number, spec_id = issue["number"], MARKER.search(issue["body"]).group(1)
    branch = f"specs/{spec_id}"
    labels = label_names(issue)
    github.set_labels(number, [l for l in labels if l != READY] + [IMPLEMENTING])
    try:
        created = ensure_branch(github, branch, base, spec_id)
        pull = ensure_pull_request(github, issue, spec_id, branch, base)
        assignees = [a["login"] for a in issue.get("assignees") or []]
        if assignees and pull.get("number"):
            github.request("POST", f"issues/{pull['number']}/assignees", {"assignees": assignees})
        github.dispatch(IMPLEMENT_WORKFLOW, base, {"issue": number, "branch": branch})
        github.comment(number, f"Implementation started on GitHub in #{pull.get('number')} "
                               f"(branch `{branch}`).")
        log(f"#{number} {spec_id}: started, {'created' if created else 'reused'} `{branch}`, "
            f"pull request #{pull.get('number')}.")
        return True
    except RuntimeError as error:
        github.set_labels(number, labels)
        github.comment(number, f"Spec Kit orchestrate could not start implementation and set the issue back "
                               f"to `{READY}`; it retries on its next run.\n\n```text\n{error}\n```")
        log(f"#{number} {spec_id}: failed to start: {error}")
        return False


def main(argv):
    github = from_env("--dry-run" in argv, agent="speckit-orchestrate")
    max_in_flight = int(os.environ.get("SPECKIT_MAX_IN_FLIGHT") or 5)
    lines = []

    def log(message):
        print(message)
        lines.append(message)

    base = github.get(f"/repos/{github.repository}")["default_branch"]
    if not github.get(f"contents/.github/workflows/{IMPLEMENT_WORKFLOW}?ref={base}", accept_missing=True):
        log(f"`{IMPLEMENT_WORKFLOW}` does not exist on `{base}`; nothing was started.")
        summary("Spec Kit orchestrate", lines)
        return 0

    issues = release_abandoned(github, github.paginate(f"issues?labels={SPEC_LABEL}&state=open&per_page=100"), log)
    slots, candidates = plan(issues, max_in_flight)
    log(f"{max_in_flight - slots} of {max_in_flight} in flight, {len(candidates)} candidate(s).")
    for issue in candidates:
        if slots <= 0:
            break
        free, blockers = unblocked(github, issue["number"])
        if not free:
            waiting = ", ".join(f"#{b['number']}" for b in blockers
                                if not (b.get("state") == "closed" and b.get("state_reason") == "completed"))
            log(f"#{issue['number']}: blocked by {waiting}.")
            continue
        if start(github, issue, base, log):
            slots -= 1
    summary("Spec Kit orchestrate", lines)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
