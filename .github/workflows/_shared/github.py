"""Small GitHub REST and GraphQL client shared by the Spec Kit workflows. Standard library only.

Import it from a workflow script with:

    sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
    from github import GitHub, from_env
"""

import json
import os
import re
import urllib.error
import urllib.request

SPEC_LABEL = "speckit:spec"
STATUS_PREFIX = "speckit:status:"
IMPLEMENT_PREFIX = "speckit:implement:"
IMPLEMENT_LOCAL = "speckit:implement:local"
IMPLEMENT_GITHUB = "speckit:implement:github"
LABELS = {
    SPEC_LABEL: ("5319e7", "Issue mirroring a Spec Kit spec"),
    IMPLEMENT_LOCAL: ("c5def5", "Someone implements this spec locally"),
    IMPLEMENT_GITHUB: ("bfdadc", "Implement this spec on GitHub once it is ready and unblocked"),
    "speckit:status:draft": ("d4c5f9", "Spec authoring is not finished"),
    "speckit:status:ready": ("0e8a16", "Spec is marked Ready and passes the deterministic checks"),
    "speckit:status:superseded": ("cfd3d7", "Spec was replaced by another spec"),
    "speckit:status:implementing": ("fbca04", "Implementation is running on GitHub"),
    "speckit:status:failed": ("d93f0b", "Implementation on GitHub stopped; comment /retry on the pull request"),
    "speckit:status:implemented": ("1d76db", "Spec is implemented and converged"),
}
MARKER = re.compile(r"<!-- speckit-spec: (\S+) -->")


def label_names(issue):
    return [label["name"] if isinstance(label, dict) else label for label in issue.get("labels", [])]


def label_group(name):
    """Return the `speckit:<group>:` prefix of a multi-level label, or None."""
    if not name.startswith("speckit:"):
        return None
    head, _, tail = name.rpartition(":")
    return head + ":" if head != "speckit" and tail else None


def is_bot(user):
    return not user or user.get("type") == "Bot" or user.get("login", "").endswith("[bot]")


class GitHub:
    def __init__(self, token, repository, api_url="https://api.github.com", dry_run=False, agent="speckit"):
        self.token, self.repository, self.api_url = token, repository, api_url.rstrip("/")
        self.dry_run, self.agent = dry_run, agent

    def request(self, method, path, data=None, accept_missing=False):
        """Call the REST API. `path` is relative to the repository unless it starts with / or http."""
        if path.startswith("http"):
            url = path
        elif path.startswith("/"):
            url = self.api_url + path
        else:
            url = f"{self.api_url}/repos/{self.repository}/{path}"
        if self.dry_run and method != "GET":
            print(f"dry-run: {method} {url} {json.dumps(data) if data is not None else ''}")
            return {}, None
        body = json.dumps(data).encode("utf-8") if data is not None else None
        headers = {"Authorization": f"Bearer {self.token}", "Accept": "application/vnd.github+json",
                   "X-GitHub-Api-Version": "2022-11-28", "User-Agent": self.agent}
        if body:
            headers["Content-Type"] = "application/json"
        request = urllib.request.Request(url, data=body, method=method, headers=headers)
        try:
            with urllib.request.urlopen(request) as response:
                text = response.read().decode("utf-8")
                return (json.loads(text) if text else {}), response.headers.get("Link")
        except urllib.error.HTTPError as error:
            if accept_missing and error.code == 404:
                return None, None
            detail = error.read().decode("utf-8", errors="replace")
            raise RuntimeError(f"{method} {url} failed with {error.code}: {detail}") from error

    def get(self, path, accept_missing=False):
        return self.request("GET", path, accept_missing=accept_missing)[0]

    def paginate(self, path, key=None):
        """Follow `Link: rel="next"`; `key` names the list inside object responses."""
        items, url = [], path
        while url:
            page, link = self.request("GET", url)
            items.extend(page[key] if key else page)
            match = re.search(r'<([^>]+)>;\s*rel="next"', link or "")
            url = match.group(1) if match else None
        return items

    def graphql(self, query, variables):
        result, _ = self.request("POST", "/graphql", {"query": query, "variables": variables})
        if result and result.get("errors"):
            raise RuntimeError(f"GraphQL failed: {result['errors']}")
        return (result or {}).get("data")

    def ensure_labels(self, log=print):
        existing = {label["name"] for label in self.paginate("labels?per_page=100")}
        for name, (color, description) in LABELS.items():
            if name not in existing:
                self.request("POST", "labels", {"name": name, "color": color, "description": description})
                log(f"Created label `{name}`.")

    def set_labels(self, number, labels):
        self.request("PUT", f"issues/{number}/labels", {"labels": sorted(set(labels))})

    def comment(self, number, body):
        self.request("POST", f"issues/{number}/comments", {"body": body})

    def dispatch(self, workflow, ref, inputs):
        self.request("POST", f"actions/workflows/{workflow}/dispatches",
                     {"ref": ref, "inputs": {k: str(v) for k, v in inputs.items()}})

    def spec_issues(self):
        """Return {spec id: issue} for every issue carrying the spec marker."""
        issues = {}
        for issue in sorted(self.paginate(f"issues?labels={SPEC_LABEL}&state=all&per_page=100"),
                            key=lambda i: i["number"]):
            match = MARKER.search(issue.get("body") or "")
            if match and "pull_request" not in issue:
                issues.setdefault(match.group(1), issue)
        return issues

    def set_draft(self, node_id, draft):
        mutation = "convertPullRequestToDraft" if draft else "markPullRequestReadyForReview"
        self.graphql(f"mutation($id: ID!) {{ {mutation}(input: {{pullRequestId: $id}}) {{ clientMutationId }} }}",
                     {"id": node_id})


def from_env(dry_run=False, agent="speckit"):
    token, repository = os.environ.get("GITHUB_TOKEN"), os.environ.get("GITHUB_REPOSITORY")
    if not token or not repository:
        raise SystemExit("GITHUB_TOKEN and GITHUB_REPOSITORY are required.")
    return GitHub(token, repository, os.environ.get("GITHUB_API_URL", "https://api.github.com"), dry_run, agent)


def summary(title, lines):
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8") as handle:
            handle.write(f"## {title}\n\n" + "\n".join(f"- {line}" for line in lines) + "\n\n")
