"""Mirror the specs under specs/ to GitHub issues: one issue per spec, its status label, its
Blocked by links, and everyone who committed to the spec folder as an assignee. Each open issue
the spec lists in `**Source issues**` is closed as a duplicate of the spec's issue.

Standard library only. Run from the repository root by the Sync workflow. Reads the spec
graph from the Herberger specs.py script and fails closed: when any spec has an error, nothing on
GitHub changes.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_SHA, GITHUB_REF_NAME, and optionally
GITHUB_SERVER_URL, GITHUB_API_URL and GITHUB_STEP_SUMMARY.

Usage: sync.py [--dry-run]   With --dry-run, report the planned changes and write nothing.
"""

import json
import os
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
from github import (IMPLEMENT_GITHUB, IMPLEMENT_PREFIX, SPEC_LABEL, STATUS_PREFIX, GitHub, is_bot,  # noqa: E402
                    label_names, summary)

SPECS_SCRIPT = Path("extensions/herberger/scripts/specs.py")
KEPT_STATUSES = ("implementing", "failed")
CLOSE_AS_DUPLICATE = ("mutation($id: ID!, $duplicate: ID!) { closeIssue(input: {issueId: $id, stateReason: DUPLICATE, "
                      "duplicateIssueId: $duplicate}) { issue { number } } }")


def load_graph():
    result = subprocess.run([sys.executable, str(SPECS_SCRIPT), "graph"], capture_output=True, text=True,
                            encoding="utf-8", check=False)
    try:
        return json.loads(result.stdout)
    except ValueError:
        raise RuntimeError(f"specs.py graph produced no JSON: {result.stderr.strip()}")


def is_implemented(spec):
    tasks = spec["tasks"]
    return spec["status"] == "Implemented" and tasks is not None and tasks["done"] > 0 and tasks["open"] == 0


def target_state(spec, labels):
    """Return (status label suffix, issue state, state_reason, open checks)."""
    if spec["superseded_by"]:
        return "superseded", "closed", "not_planned", []
    if is_implemented(spec):
        return "implemented", "closed", "completed", []
    checks = list(spec["checks"])
    if spec["status"] == "Implemented":
        tasks = spec["tasks"] or {"open": 0}
        checks.append(f"Status is `Implemented` but {tasks['open']} task(s) are open.")
    current = next((l[len(STATUS_PREFIX):] for l in labels if l.startswith(STATUS_PREFIX)), None)
    if current in KEPT_STATUSES:
        return current, "open", None, checks
    if spec["status"] == "Implemented":
        return (current if current in ("draft", "ready") else "draft"), "open", None, checks
    if spec["status"] == "Ready" and not checks:
        return "ready", "open", None, []
    return "draft", "open", None, checks


def render_body(spec, status, checks, numbers, specs, context, sources=()):
    def ref(spec_id):
        return f"#{numbers[spec_id]} {specs[spec_id]['title']}" if numbers.get(spec_id) else spec_id

    link = f"{context['server']}/{context['repository']}/tree/{context['ref']}/{spec['path']}"
    lines = [f"<!-- speckit-spec: {spec['id']} -->",
             f"**Spec:** [{spec['path']}]({link})",
             f"**Status:** {status}",
             f"**Synced from:** `{context['sha'][:7]}`"]
    if spec["superseded_by"]:
        lines.append(f"**Superseded by:** {ref(spec['superseded_by'][0])}")
    if spec.get("workflow_tasks"):
        lines.append(f"**Implement:** locally only; {', '.join(spec['workflow_tasks'])} change "
                     "`.github/workflows/`, which GitHub implementation cannot push.")
    if checks:
        lines += ["", "### Open checks", ""] + [f"- {c}" for c in checks]
    lines += ["", "### Dependencies", ""]
    lines += [f"- {ref(d['id'])}: {d['reason']}" for d in spec["dependencies"]] or ["None"]
    lines += ["", "### Supersedes", ""]
    lines += [f"- {ref(s['id'])}" for s in spec["supersedes"]] or ["None"]
    if sources:
        lines += ["", "### Replaces", ""] + list(sources)
    lines += ["", "> Maintained by **Sync**. Edit the spec in the repository; changes to this body "
                  "are overwritten. Use comments for discussion."]
    return "\n".join(lines)


def sync(github, graph, context, log):
    specs = graph["specs"]
    github.ensure_labels(log)
    issues = github.spec_issues()

    for spec_id in sorted(specs):
        if spec_id not in issues:
            created, _ = github.request("POST", "issues", {
                "title": specs[spec_id]["title"], "body": f"<!-- speckit-spec: {spec_id} -->",
                "labels": [SPEC_LABEL]})
            issues[spec_id] = created or {"labels": [], "state": "open"}
            log(f"{spec_id}: created issue #{issues[spec_id].get('number', '(dry run)')}.")
    numbers = {k: v.get("number") for k, v in issues.items()}

    for spec_id in sorted(specs):
        spec, issue = specs[spec_id], issues[spec_id]
        number = issue.get("number")
        labels = label_names(issue)
        status, state, reason, checks = target_state(spec, labels)
        keep = [l for l in labels if not l.startswith(STATUS_PREFIX) and l != SPEC_LABEL]
        if status == "implemented":
            keep = [l for l in keep if not l.startswith(IMPLEMENT_PREFIX)]
        local_only = bool(spec.get("workflow_tasks")) and IMPLEMENT_GITHUB in keep
        if local_only:
            keep.remove(IMPLEMENT_GITHUB)
        new_labels = sorted([SPEC_LABEL, STATUS_PREFIX + status] + keep)
        sources = replace_sources(github, spec, issue, set(numbers.values()), log)
        body = render_body(spec, status, checks, numbers, specs, context, sources)
        update = {}
        if issue.get("title") != spec["title"]:
            update["title"] = spec["title"]
        if (issue.get("body") or "") != body:
            update["body"] = body
        if sorted(labels) != new_labels:
            update["labels"] = new_labels
        if issue.get("state") != state:
            update["state"] = state
            update["state_reason"] = reason or "reopened"
        if not update:
            log(f"{spec_id}: #{number} {status}, unchanged.")
        elif number:
            github.request("PATCH", f"issues/{number}", update)
            log(f"{spec_id}: #{number} {status}, updated {', '.join(sorted(update))}.")
            if update.get("state") == "closed" and status == "superseded":
                github.request("POST", f"issues/{number}/comments", {
                    "body": f"Closed as not planned: superseded by {render_ref(spec, numbers)}."})
        else:
            log(f"{spec_id}: new issue would be {status}.")
        if local_only and number:
            github.comment(number, f"Removed `{IMPLEMENT_GITHUB}`: {', '.join(spec['workflow_tasks'])} change "
                                   "`.github/workflows/`, which GitHub implementation cannot push. Implement "
                                   "this spec locally with `/speckit-implement`.")
        if not number:
            continue

        add_committers(github, spec, issue, context["ref"], log)

        wanted = {issues[d["id"]].get("id") for d in spec["dependencies"] if d["id"] in issues} - {None}
        current = {i["id"] for i in github.paginate(f"issues/{number}/dependencies/blocked_by?per_page=100")}
        for issue_id in sorted(wanted - current):
            github.request("POST", f"issues/{number}/dependencies/blocked_by", {"issue_id": issue_id})
            log(f"{spec_id}: #{number} added a Blocked by link.")
        for issue_id in sorted(current - wanted):
            github.request("DELETE", f"issues/{number}/dependencies/blocked_by/{issue_id}")
            log(f"{spec_id}: #{number} removed a Blocked by link.")

    for spec_id, issue in sorted(issues.items()):
        if spec_id not in specs and issue.get("state") == "open":
            github.request("PATCH", f"issues/{issue['number']}", {"state": "closed", "state_reason": "not_planned"})
            github.request("POST", f"issues/{issue['number']}/comments",
                           {"body": f"Closed as not planned: `specs/{spec_id}` no longer exists."})
            log(f"{spec_id}: #{issue['number']} closed, spec removed.")


def replace_sources(github, spec, issue, spec_numbers, log):
    """Close each open source issue as a duplicate of the spec's issue; never reopen one.

    Returns the body lines listing the source issues, with a note for entries that cannot be replaced.
    """
    lines = []
    fix = "; remove it from `**Source issues**`."
    for number in spec.get("source_issues") or []:
        if number in spec_numbers:
            lines.append(f"- #{number}: is a spec issue{fix}")
            continue
        source = github.get(f"issues/{number}", accept_missing=True)
        if not source:
            lines.append(f"- #{number}: not found{fix}")
        elif "pull_request" in source:
            lines.append(f"- #{number}: is a pull request{fix}")
        else:
            lines.append(f"- #{number}")
            if source.get("state") == "open" and issue.get("number") and issue.get("node_id"):
                github.graphql(CLOSE_AS_DUPLICATE, {"id": source["node_id"], "duplicate": issue["node_id"]})
                log(f"{spec['id']}: #{number} closed as a duplicate of #{issue['number']}.")
    return lines


def add_committers(github, spec, issue, ref, log):
    """Assign everyone who committed to the spec folder; never remove an assignee."""
    commits = github.paginate(f"commits?path={spec['path']}&sha={ref}&per_page=100")
    logins = {c["author"]["login"] for c in commits if c.get("author") and not is_bot(c["author"])}
    current = {a["login"] for a in issue.get("assignees") or []}
    missing = sorted(logins - current)
    if missing:
        github.request("POST", f"issues/{issue['number']}/assignees", {"assignees": missing})
        log(f"{spec['id']}: #{issue['number']} assigned {', '.join('@' + m for m in missing)}.")


def render_ref(spec, numbers):
    replacement = spec["superseded_by"][0]
    return f"#{numbers[replacement]}" if numbers.get(replacement) else f"`{replacement}`"


def main(argv):
    dry_run = "--dry-run" in argv
    lines = []

    def log(message):
        print(message)
        lines.append(message)

    def write_summary(title):
        summary(title, lines)

    graph = load_graph()
    if graph.get("status") != "ok":
        for spec in graph.get("specs", {}).values():
            for error in spec["errors"]:
                location = error["file"] + (f":{error['line']}" if error["line"] else "")
                log(f"error: {location}: {error['message']}")
        log("Nothing was changed on GitHub; fix the errors above.")
        write_summary("Sync failed")
        return 1

    token = os.environ.get("GITHUB_TOKEN")
    repository = os.environ.get("GITHUB_REPOSITORY")
    if not token or not repository:
        print("GITHUB_TOKEN and GITHUB_REPOSITORY are required.")
        return 1
    context = {"server": os.environ.get("GITHUB_SERVER_URL", "https://github.com"), "repository": repository,
               "ref": os.environ.get("GITHUB_REF_NAME", "main"), "sha": os.environ.get("GITHUB_SHA", "0000000")}
    github = GitHub(token, repository, os.environ.get("GITHUB_API_URL", "https://api.github.com"), dry_run,
                    "speckit-sync")
    try:
        sync(github, graph, context, log)
    except RuntimeError as error:
        log(f"error: {error}")
        write_summary("Sync failed")
        return 1
    write_summary("Sync")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
