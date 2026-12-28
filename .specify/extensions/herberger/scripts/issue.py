"""Resolve a GitHub issue reference into a feature description for /speckit-specify.

Usage: issue.py <reference>, where the reference is `#123`, `owner/repo#123` or an issue URL.
Prints one JSON object: `status` (`resolved`, `skip` when the input names no issue, or `error`),
the issue's `number`, `url`, `title` and `state`, `has_spec_input` (whether the body has a
`## Spec input` section) and `feature_description`: that section, or the whole body when it has
none, after a `Source issue: <url>` line. Reads the issue with the `gh` CLI. Standard library only.
Writes nothing. Exit code 0 unless the status is `error`.
"""

import json
import re
import subprocess
import sys

REFERENCE = re.compile(
    r"^(?:#(?P<number>\d+)"
    r"|(?P<repo>[\w.-]+/[\w.-]+)#(?P<repo_number>\d+)"
    r"|(?P<url>https://[^\s/]+/[\w.-]+/[\w.-]+/issues/\d+)/?)$")
SPEC_INPUT = re.compile(r"^##[ \t]+Spec input[ \t]*$", re.IGNORECASE | re.MULTILINE)
NEXT_SECTION = re.compile(r"^##[ \t]+\S", re.MULTILINE)


def parse_reference(text):
    """The `gh issue view` arguments for a reference, or None when it is not one."""
    match = REFERENCE.match((text or "").strip())
    if not match:
        return None
    if match.group("number"):
        return [match.group("number")]
    if match.group("repo"):
        return [match.group("repo_number"), "--repo", match.group("repo")]
    return [match.group("url")]


def spec_input(body):
    """The `## Spec input` section of an issue body without its heading, or None."""
    start = SPEC_INPUT.search(body or "")
    if not start:
        return None
    rest = body[start.end():]
    end = NEXT_SECTION.search(rest)
    return (rest[:end.start()] if end else rest).strip() or None


def _view(arguments):
    return subprocess.run(["gh", "issue", "view", *arguments, "--json", "number,url,title,state,body"],
                          capture_output=True, text=True, encoding="utf-8", check=False)


def resolve(reference, view=_view):
    arguments = parse_reference(reference)
    if arguments is None:
        return {"status": "skip", "error": None}
    try:
        completed = view(arguments)
    except OSError:
        return {"status": "error", "error": "The `gh` CLI could not be run; install it and sign in."}
    if completed.returncode != 0:
        return {"status": "error",
                "error": f"`gh issue view {' '.join(arguments)}` failed: {completed.stderr.strip()}"}
    try:
        issue = json.loads(completed.stdout)
    except ValueError:
        return {"status": "error", "error": "`gh issue view` returned output that is not JSON."}
    section = spec_input(issue.get("body"))
    text = section or (issue.get("body") or "").strip() or issue.get("title", "")
    return {"status": "resolved", "number": issue.get("number"), "url": issue.get("url"),
            "title": issue.get("title"), "state": issue.get("state"),
            "has_spec_input": section is not None,
            "feature_description": f"Source issue: {issue.get('url')}\n\n{text}", "error": None}


def main(argv):
    result = resolve(argv[1] if len(argv) > 1 else "")
    print(json.dumps(result))
    return 1 if result["status"] == "error" else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
