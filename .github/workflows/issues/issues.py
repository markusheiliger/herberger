"""Handle the issue events of the Issues workflow.

labeled   Keep one value per multi-level Spec Kit label group: when a label such as
          `speckit:implement:github` is added, every other label of the same group
          (`speckit:implement:*`) is removed. Single-level labels such as `speckit:spec` are ignored.
          When the added label is `speckit:implement:github` and still on the issue, start the
          orchestrate workflow, so the requested implementation starts right away.
closed    An issue closed as completed may unblock specs waiting for it: start the orchestrate workflow.

Orchestrate runs on the default branch. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_PATH.
"""

import json
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
from github import from_env, label_group, label_names, summary  # noqa: E402

IMPLEMENT_GITHUB = "speckit:implement:github"
ORCHESTRATE = "orchestrate.yml"


def conflicting(added, labels):
    group = label_group(added)
    if group is None:
        return []
    return sorted(l for l in labels if l != added and l.startswith(group) and label_group(l) == group)


def orchestrate(github, event):
    github.dispatch(ORCHESTRATE, event["repository"]["default_branch"], {})
    return f"#{event['issue']['number']}: started the orchestrate workflow."


def labeled(event):
    added, issue = event["label"]["name"], event["issue"]
    remove = conflicting(added, label_names(issue))
    if not remove and added != IMPLEMENT_GITHUB:
        return [f"#{issue['number']}: `{added}` has no conflicting labels."]
    github = from_env(agent="speckit-issues")
    current = label_names(github.get(f"issues/{issue['number']}"))
    if added not in current:
        return [f"#{issue['number']}: `{added}` was removed again meanwhile; nothing to do."]
    lines = []
    if remove:
        github.set_labels(issue["number"], [l for l in current if l not in remove])
        lines.append(f"#{issue['number']}: `{added}` replaced {', '.join(f'`{l}`' for l in remove)}.")
    if added == IMPLEMENT_GITHUB:
        lines.append(orchestrate(github, event))
    return lines


def closed(event):
    issue = event["issue"]
    if issue.get("state_reason") != "completed":
        return [f"#{issue['number']}: closed as {issue.get('state_reason') or 'unknown'}; nothing to do."]
    return [orchestrate(from_env(agent="speckit-issues"), event)]


def main():
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    handler = {"labeled": labeled, "closed": closed}.get(event.get("action"))
    lines = handler(event) if handler else [f"`{event.get('action')}` events are not handled."]
    print("\n".join(lines))
    summary("Issues", lines)
    return 0


if __name__ == "__main__":
    sys.exit(main())
