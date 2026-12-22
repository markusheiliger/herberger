"""Keep one value per multi-level Spec Kit label group on an issue.

When a label such as `speckit:implement:github` is added, every other label of the same group
(`speckit:implement:*`) is removed. Single-level labels such as `speckit:spec` are ignored.
Standard library only. Run by the Spec Kit labels workflow on `issues: labeled`.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_PATH.
"""

import json
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
from github import from_env, label_group, label_names, summary  # noqa: E402


def conflicting(added, labels):
    group = label_group(added)
    if group is None:
        return []
    return sorted(l for l in labels if l != added and l.startswith(group) and label_group(l) == group)


def main():
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    added, issue = event["label"]["name"], event["issue"]
    remove = conflicting(added, label_names(issue))
    if not remove:
        print(f"#{issue['number']}: `{added}` has no conflicting labels.")
        return 0
    github = from_env(agent="speckit-labels")
    current = label_names(github.get(f"issues/{issue['number']}"))
    if added not in current:
        print(f"#{issue['number']}: `{added}` was removed again meanwhile; nothing to do.")
        return 0
    github.set_labels(issue["number"], [l for l in current if l not in remove])
    lines = [f"#{issue['number']}: `{added}` replaced {', '.join(f'`{l}`' for l in remove)}."]
    print(lines[0])
    summary("Spec Kit labels", lines)
    return 0


if __name__ == "__main__":
    sys.exit(main())
