"""Mirror the specs under specs/ to GitHub issues: one issue per spec, its status label, and its
Blocked by links.

Standard library only. Run from the repository root by the Spec Kit sync workflow. Reads the spec
graph from the Herberger specs.py script and fails closed: when any spec has an error, nothing on
GitHub changes.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_SHA, GITHUB_REF_NAME, and optionally
GITHUB_SERVER_URL, GITHUB_API_URL and GITHUB_STEP_SUMMARY.

Usage: sync.py [--dry-run]   With --dry-run, report the planned changes and write nothing.
"""

import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

SPECS_SCRIPT = Path("extensions/herberger/scripts/specs.py")
MARKER = re.compile(r"<!-- speckit-spec: (\S+) -->")
SPEC_LABEL = "speckit:spec"
LOCAL_LABEL = "speckit:local"
STATUS_PREFIX = "speckit:status:"
LABELS = {
    SPEC_LABEL: ("5319e7", "Issue mirroring a Spec Kit spec"),
    LOCAL_LABEL: ("c5def5", "Someone chose to implement this spec locally"),
    "speckit:status:draft": ("d4c5f9", "Spec authoring is not finished"),
    "speckit:status:ready": ("0e8a16", "Spec is marked Ready and passes the deterministic checks"),
    "speckit:status:superseded": ("cfd3d7", "Spec was replaced by another spec"),
    "speckit:status:implementing": ("fbca04", "Implementation has started on GitHub"),
    "speckit:status:implemented": ("1d76db", "Spec is implemented and converged"),
}


class GitHub:
    def __init__(self, token, repository, api_url, dry_run):
        self.token, self.repository, self.api_url, self.dry_run = token, repository, api_url, dry_run

    def request(self, method, path, data=None):
        url = path if path.startswith("http") else f"{self.api_url}/repos/{self.repository}/{path}"
        if self.dry_run and method != "GET":
            print(f"dry-run: {method} {url} {json.dumps(data) if data is not None else ''}")
            return {}, None
        body = json.dumps(data).encode("utf-8") if data is not None else None
        headers = {"Authorization": f"Bearer {self.token}", "Accept": "application/vnd.github+json",
                   "User-Agent": "speckit-sync"}
        if body:
            headers["Content-Type"] = "application/json"
        request = urllib.request.Request(url, data=body, method=method, headers=headers)
        try:
            with urllib.request.urlopen(request) as response:
                text = response.read().decode("utf-8")
                return (json.loads(text) if text else {}), response.headers.get("Link")
        except urllib.error.HTTPError as error:
            detail = error.read().decode("utf-8", errors="replace")
            raise RuntimeError(f"{method} {url} failed with {error.code}: {detail}") from error

    def paginate(self, path):
        items, url = [], path
        while url:
            page, link = self.request("GET", url)
            items.extend(page)
            match = re.search(r'<([^>]+)>;\s*rel="next"', link or "")
            url = match.group(1) if match else None
        return items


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
    if current == "implementing":
        return "implementing", "open", None, checks
    if spec["status"] == "Implemented":
        return (current if current in ("draft", "ready") else "draft"), "open", None, checks
    if spec["status"] == "Ready" and not checks:
        return "ready", "open", None, []
    return "draft", "open", None, checks


def render_body(spec, status, checks, numbers, specs, context):
    def ref(spec_id):
        return f"#{numbers[spec_id]} {specs[spec_id]['title']}" if numbers.get(spec_id) else spec_id

    link = f"{context['server']}/{context['repository']}/tree/{context['ref']}/{spec['path']}"
    lines = [f"<!-- speckit-spec: {spec['id']} -->",
             f"**Spec:** [{spec['path']}]({link})",
             f"**Status:** {status}",
             f"**Synced from:** `{context['sha'][:7]}`"]
    if spec["superseded_by"]:
        lines.append(f"**Superseded by:** {ref(spec['superseded_by'][0])}")
    if checks:
        lines += ["", "### Open checks", ""] + [f"- {c}" for c in checks]
    lines += ["", "### Dependencies", ""]
    lines += [f"- {ref(d['id'])}: {d['reason']}" for d in spec["dependencies"]] or ["None"]
    lines += ["", "### Supersedes", ""]
    lines += [f"- {ref(s['id'])}" for s in spec["supersedes"]] or ["None"]
    lines += ["", "> Maintained by **Spec Kit sync**. Edit the spec in the repository; changes to this body "
                  "are overwritten. Use comments for discussion."]
    return "\n".join(lines)


def sync(github, graph, context, log):
    specs = graph["specs"]
    existing = {label["name"] for label in github.paginate("labels?per_page=100")}
    for name, (color, description) in LABELS.items():
        if name not in existing:
            github.request("POST", "labels", {"name": name, "color": color, "description": description})
            log(f"Created label `{name}`.")

    issues = {}
    query = urllib.parse.urlencode({"labels": SPEC_LABEL, "state": "all", "per_page": 100})
    for issue in sorted(github.paginate(f"issues?{query}"), key=lambda i: i["number"]):
        match = MARKER.search(issue.get("body") or "")
        if match and "pull_request" not in issue:
            issues.setdefault(match.group(1), issue)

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
        labels = [l["name"] if isinstance(l, dict) else l for l in issue.get("labels", [])]
        status, state, reason, checks = target_state(spec, labels)
        keep = [l for l in labels if not l.startswith(STATUS_PREFIX) and l != SPEC_LABEL]
        if status == "implemented":
            keep = [l for l in keep if l != LOCAL_LABEL]
        new_labels = sorted([SPEC_LABEL, STATUS_PREFIX + status] + keep)
        body = render_body(spec, status, checks, numbers, specs, context)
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
        if not number:
            continue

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


def render_ref(spec, numbers):
    replacement = spec["superseded_by"][0]
    return f"#{numbers[replacement]}" if numbers.get(replacement) else f"`{replacement}`"


def main(argv):
    dry_run = "--dry-run" in argv
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    lines = []

    def log(message):
        print(message)
        lines.append(f"- {message}")

    def write_summary(title):
        if summary_path:
            with open(summary_path, "a", encoding="utf-8") as summary:
                summary.write(f"## {title}\n\n" + "\n".join(lines) + "\n")

    graph = load_graph()
    if graph.get("status") != "ok":
        for spec in graph.get("specs", {}).values():
            for error in spec["errors"]:
                location = error["file"] + (f":{error['line']}" if error["line"] else "")
                log(f"error: {location}: {error['message']}")
        log("Nothing was changed on GitHub; fix the errors above.")
        write_summary("Spec Kit sync failed")
        return 1

    token = os.environ.get("GITHUB_TOKEN")
    repository = os.environ.get("GITHUB_REPOSITORY")
    if not token or not repository:
        print("GITHUB_TOKEN and GITHUB_REPOSITORY are required.")
        return 1
    context = {"server": os.environ.get("GITHUB_SERVER_URL", "https://github.com"), "repository": repository,
               "ref": os.environ.get("GITHUB_REF_NAME", "main"), "sha": os.environ.get("GITHUB_SHA", "0000000")}
    github = GitHub(token, repository, os.environ.get("GITHUB_API_URL", "https://api.github.com"), dry_run)
    try:
        sync(github, graph, context, log)
    except RuntimeError as error:
        log(f"error: {error}")
        write_summary("Spec Kit sync failed")
        return 1
    write_summary("Spec Kit sync")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
