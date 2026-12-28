"""Choose where a spec is implemented by setting its issue's `speckit:implement:*` label, and report
its GitHub state as JSON.

Standard library only; talks to GitHub through the `gh` CLI. Optimistic: when GitHub cannot be
reached, the spec has no issue yet, or it runs inside GitHub Actions, it reports `skipped` and exits
0 so implementation continues.

Usage (from the repository root):

  dispatch.py local [FEATURE_DIR]    Set `speckit:implement:local` and comment who started.
  dispatch.py github [FEATURE_DIR]   Set `speckit:implement:github`; the orchestrate workflow starts
                                     implementation once the spec is ready and unblocked. A stale
                                     `implementing` or `failed` status whose pull request was closed
                                     without merging is reset to `ready` first.
  dispatch.py status [FEATURE_DIR]   Only report the issue and its labels.
"""

import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

SPEC_LABEL = "speckit:spec"
IMPLEMENT_LABELS = {"local": "speckit:implement:local", "github": "speckit:implement:github"}
IMPLEMENTING_LABEL = "speckit:status:implementing"
READY_LABEL = "speckit:status:ready"
STALE_LABELS = (IMPLEMENTING_LABEL, "speckit:status:failed")


def marker(spec_id):
    return f"<!-- speckit-spec: {spec_id} -->"


def resolve_feature_dir(root, argument=None):
    value = argument or os.environ.get("SPECIFY_FEATURE_DIRECTORY")
    if not value:
        try:
            value = json.loads((root / ".specify" / "feature.json").read_text(encoding="utf-8")).get(
                "feature_directory")
        except (OSError, ValueError, AttributeError):
            value = None
    return Path(value) if value else None


def _gh(*args):
    result = subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf-8",
                            errors="replace", check=False)
    if result.returncode != 0:
        raise RuntimeError(result.stderr.strip() or f"gh {' '.join(args)} failed")
    return result.stdout


def find_issue(spec_id, gh=_gh):
    output = gh("api", "--paginate", f"repos/{{owner}}/{{repo}}/issues?labels={SPEC_LABEL}&state=all&per_page=100",
                "--jq", ".[] | {number, html_url, state, body, labels: [.labels[].name]} | @json")
    for line in output.splitlines():
        issue = json.loads(json.loads(line)) if line.startswith('"') else json.loads(line)
        if marker(spec_id) in (issue.get("body") or ""):
            return issue
    return None


def latest_pull(spec_id, gh=_gh):
    output = gh("api", f"repos/{{owner}}/{{repo}}/pulls?head={{owner}}:specs/{spec_id}&state=all"
                       "&sort=created&direction=desc&per_page=1",
                "--jq", ".[0] // empty | {number, state, merged_at}").strip()
    return json.loads(output) if output else None


def release_cancelled(spec_id, number, labels, gh=_gh):
    """Reset a stale `implementing` or `failed` status to `ready` when the spec's latest pull request
    was closed without merging. Otherwise the orchestrate workflow's cancellation cleanup would run
    after the new `speckit:implement:github` request and remove it again. Returns the new labels."""
    stale = [label for label in STALE_LABELS if label in labels]
    if not stale:
        return labels
    pull = latest_pull(spec_id, gh)
    if not pull or pull.get("state") != "closed" or pull.get("merged_at"):
        return labels
    for label in stale:
        gh("api", "-X", "DELETE", f"repos/{{owner}}/{{repo}}/issues/{number}/labels/{label}")
    if READY_LABEL not in labels:
        gh("api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{number}/labels", "-f", f"labels[]={READY_LABEL}")
    gh("api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{number}/comments",
       "-f", f"body=#{pull['number']} was closed without merging, so the issue is `{READY_LABEL}` again before "
             "implementation on GitHub is requested anew.")
    return [label for label in labels if label not in stale] + ([] if READY_LABEL in labels else [READY_LABEL])


def run(command, spec_id, gh=_gh, environ=os.environ):
    result = {"status": "ok", "spec": spec_id, "runner": "local", "issue": None, "url": None, "labels": [],
              "implementing": False, "message": None}
    if environ.get("GITHUB_ACTIONS") == "true":
        result.update(status="skipped", runner="github",
                      message="Running on GitHub Actions; the workflows own the labels.")
        return result
    if shutil.which("gh") is None and gh is _gh:
        result.update(status="skipped", message="The `gh` CLI is not on PATH; GitHub was not updated.")
        return result
    try:
        issue = find_issue(spec_id, gh)
        if issue is None:
            result.update(status="skipped", message="The spec has no issue yet; Spec Kit sync creates it when "
                                                    "the spec reaches the default branch.")
            return result
        labels = list(issue["labels"])
        if command == "github":
            labels = release_cancelled(spec_id, issue["number"], labels, gh)
        result.update(issue=issue["number"], url=issue["html_url"], labels=labels,
                      implementing=IMPLEMENTING_LABEL in labels)
        wanted = IMPLEMENT_LABELS.get(command)
        if wanted and wanted not in labels:
            gh("api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue['number']}/labels",
               "-f", f"labels[]={wanted}")
            for other in IMPLEMENT_LABELS.values():
                if other != wanted and other in labels:
                    gh("api", "-X", "DELETE", f"repos/{{owner}}/{{repo}}/issues/{issue['number']}/labels/{other}")
                    labels.remove(other)
            labels.append(wanted)
            if command == "local":
                login = gh("api", "user", "--jq", ".login").strip()
                gh("api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue['number']}/comments",
                   "-f", f"body=Implementation started locally by @{login}.")
            result["labels"] = labels
    except (RuntimeError, ValueError, KeyError) as error:
        result.update(status="skipped", message=f"GitHub could not be updated: {error}")
    return result


def main(argv):
    command = argv[0] if argv else ""
    if command not in ("local", "github", "status"):
        print(__doc__)
        return 2
    folder = resolve_feature_dir(Path.cwd(), argv[1] if len(argv) > 1 else None)
    if folder is None:
        print(json.dumps({"status": "error", "message": "No feature directory was found."}))
        return 1
    print(json.dumps(run(command, folder.name), indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
