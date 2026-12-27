"""Set the `speckit/review-gate` status on a pull request's head; `_shared/gate.py` has the rules.

Runs on pull request and review events. The pull request is read again, so the status reflects its
current head and draft state. Standard library only.

Environment: GITHUB_TOKEN, GITHUB_REPOSITORY, GITHUB_EVENT_PATH, GITHUB_SERVER_URL, GITHUB_RUN_ID.
"""

import json
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "_shared"))
import gate  # noqa: E402
from github import from_env, summary  # noqa: E402


def main():
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    github = from_env(agent="speckit-gate")
    pull = github.get(f"pulls/{event['pull_request']['number']}")
    url = (f"{os.environ.get('GITHUB_SERVER_URL', 'https://github.com')}/{github.repository}"
           f"/actions/runs/{os.environ.get('GITHUB_RUN_ID', '')}")
    state, description = gate.update(github, pull, url)
    summary("Review gate", [f"`{state}` on {pull['head']['sha'][:7]}: {description}"])
    print(f"{state}: {description}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
