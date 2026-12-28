"""Parse and validate the Spec Kit specs under specs/ and report facts as JSON.

Standard library only. Shared by the Herberger hooks (dependencies, readiness, complete) and the
Spec Kit sync workflow, so every consumer reads specs the same way.

Commands (run from the repository root):

  parse [FEATURE_DIR]          One spec: facts, its errors and warnings, undeclared references.
  graph                        All specs: facts and dependency graph; exit 1 on any error.
  check                        All specs: human-readable errors and warnings; exit 1 on any error.
  ready [FEATURE_DIR]          Readiness facts: spec, publishing and GitHub blockers, warnings.
  status FEATURE_DIR VALUE     Set the spec's **Status** field to Draft, Ready or Implemented.

FEATURE_DIR defaults to SPECIFY_FEATURE_DIRECTORY, then .specify/feature.json.

`parse` and `ready` report `runner`: `github` inside GitHub Actions, where the implement workflow
owns the spec branch, status and labels, otherwise `local`. On `github`, `ready` has no publishing
blockers and counts the GitHub blockers as spec blockers.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

SPECS_DIR = "specs"
STATUSES = ("Draft", "Ready", "Implemented")
SPEC_ID = re.compile(r"^\d{8}-\d{6}-[a-z0-9]+(?:-[a-z0-9]+)*$")
ID_START = re.compile(r"(?<![\w-])\d{8}-\d{6}-[a-z0-9]")
ENTRY = re.compile(r"^- \[(?P<title>[^\]]+)\]\(\.\./(?P<id>[^/)\s]+)/spec\.md\): (?P<reason>\S.*)$")
SUPERSEDES_ENTRY = re.compile(r"^- \[(?P<title>[^\]]+)\]\(\.\./(?P<id>[^/)\s]+)/spec\.md\)(?:: (?P<reason>\S.*))?$")
HEADING = re.compile(r"^(#{1,6}) +(.*?)\s*$")
STATUS_LINE = re.compile(r"^\*\*Status\*\*:[ \t]*(.*?)[ \t]*\r?$", re.M)
SOURCE_ISSUES_LINE = re.compile(r"^\*\*Source issues\*\*:[ \t]*(.*?)[ \t]*\r?$", re.M)
SOURCE_ISSUE_INPUT = re.compile(r"Source issue: https://[^\s/]+/[\w.-]+/[\w.-]+/issues/(\d+)")
ISSUE_REF = re.compile(r"^#(\d+)$")
TITLE_PREFIX = "Feature Specification:"
TASK = re.compile(r"^\s*- \[(?P<mark>[ xX])\]")
CLARIFICATION = "[NEEDS CLARIFICATION:"
SUPERSEDED_NOTE = re.compile(r"superseded by", re.I)
TASK_ID = re.compile(r"^\s*- \[ \] (T\d+)\b")
WORKFLOWS_PATH = ".github/workflows/"


def _read(path):
    return path.read_text(encoding="utf-8")


def _strip_comments(text):
    """Blank out HTML comments but keep line numbers."""
    return re.sub(r"<!--.*?-->", lambda m: "\n" * m.group().count("\n"), text, flags=re.S)


def _lines(text):
    """Split into lines, marking lines inside fenced code blocks."""
    result, fenced = [], False
    for line in text.splitlines():
        stripped = line.lstrip()
        if stripped.startswith("```") or stripped.startswith("~~~"):
            fenced = not fenced
            result.append((line, True))
            continue
        result.append((line, fenced))
    return result


def _sections(lines):
    """Return level-2 sections as {name: [(start, end)]}; end is exclusive, start is the heading."""
    headings = []
    for index, (line, fenced) in enumerate(lines):
        match = None if fenced else HEADING.match(line)
        if match:
            headings.append((index, len(match.group(1)), match.group(2)))
    sections = {}
    for position, (index, level, name) in enumerate(headings):
        if level != 2:
            continue
        end = next((h[0] for h in headings[position + 1:] if h[1] <= 2), len(lines))
        sections.setdefault(name, []).append((index, end))
    return sections, headings


def _entries_block(lines, start, end, headings):
    """Lines of a section up to its first subheading, as (line_number, text)."""
    stop = next((h[0] for h in headings if start < h[0] < end), end)
    return [(i + 1, lines[i][0].strip()) for i in range(start + 1, stop) if lines[i][0].strip()]


def _error(errors, path, line, message):
    errors.append({"file": path, "line": line, "message": message})


def _parse_entries(block, pattern, path, errors, section, allow_none):
    entries, seen = [], set()
    if allow_none and len(block) == 1 and block[0][1] == "None":
        return entries
    if not block:
        message = "is empty; write `None` when there are no dependencies." if allow_none \
            else "is empty; remove the section when nothing is superseded."
        _error(errors, path, None, f"`## {section}` {message}")
        return entries
    for line_number, text in block:
        if text == "None":
            _error(errors, path, line_number, f"`None` must be the only line in `## {section}`.")
            continue
        match = pattern.match(text)
        if not match:
            expected = "- [Title](../<spec-id>/spec.md): <what is needed>" if section == "Dependencies" \
                else "- [Title](../<spec-id>/spec.md)"
            _error(errors, path, line_number, f"Invalid `## {section}` line; expected `{expected}`.")
            continue
        spec_id = match.group("id")
        if not SPEC_ID.match(spec_id):
            _error(errors, path, line_number, f"`{spec_id}` is not a spec ID.")
            continue
        if spec_id in seen:
            _error(errors, path, line_number, f"`{spec_id}` is listed twice in `## {section}`.")
            continue
        seen.add(spec_id)
        entries.append({"id": spec_id, "title": match.group("title"), "reason": match.group("reason"),
                        "line": line_number})
    return entries


def _count_tasks(path):
    if not path.is_file():
        return None
    done = open_ = 0
    for line, fenced in _lines(_read(path)):
        match = None if fenced else TASK.match(line)
        if match:
            if match.group("mark") == " ":
                open_ += 1
            else:
                done += 1
    return {"done": done, "open": open_}


def _workflow_tasks(path):
    """Open tasks that change files under .github/workflows/, which GitHub implementation cannot push."""
    if not path.is_file():
        return []
    return [match.group(1) for line, fenced in _lines(_read(path))
            if not fenced and WORKFLOWS_PATH in line and (match := TASK_ID.match(line))]


def _checklists(folder, root):
    result = []
    directory = folder / "checklists"
    if not directory.is_dir():
        return result
    for path in sorted(directory.glob("*.md")):
        counts = _count_tasks(path)
        result.append({"file": path.relative_to(root).as_posix(), "checked": counts["done"],
                       "unchecked": counts["open"]})
    return result


def _clarifications(folder, root):
    found = []
    for path in sorted(folder.rglob("*.md")):
        for number, line in enumerate(_strip_comments(_read(path)).splitlines(), 1):
            if CLARIFICATION in line:
                found.append({"file": path.relative_to(root).as_posix(), "line": number})
    return found


def _references(folder, root, own_id, known_ids, excluded_lines):
    """Find mentions of other known spec IDs in the spec folder, outside excluded spec.md lines."""
    found = []
    ordered = sorted(known_ids, key=len, reverse=True)
    for path in sorted(folder.rglob("*.md")):
        relative = path.relative_to(root).as_posix()
        skip = excluded_lines if path.name == "spec.md" and path.parent == folder else set()
        for number, line in enumerate(_strip_comments(_read(path)).splitlines(), 1):
            if number in skip:
                continue
            for match in ID_START.finditer(line):
                rest = line[match.start():]
                spec_id = next((k for k in ordered if rest.startswith(k)
                                and not re.match(r"[a-z0-9-]", rest[len(k):len(k) + 1] or " ")), None)
                if spec_id and spec_id != own_id:
                    found.append({"id": spec_id, "file": relative, "line": number})
    return found


def _source_issues(text, path, errors):
    """Issue numbers from the optional `**Source issues**:` field; the input's source issue must be listed."""
    fields = list(SOURCE_ISSUES_LINE.finditer(text))
    numbers = []
    if len(fields) > 1:
        _error(errors, path, text[:fields[1].start()].count("\n") + 1, "`**Source issues**:` appears more than once.")
    if fields:
        value, line = fields[0].group(1), text[:fields[0].start()].count("\n") + 1
        if value != "None":
            for item in (part.strip() for part in value.split(",")):
                match = ISSUE_REF.match(item)
                if not match:
                    _error(errors, path, line, f"Source issue `{item}` must be `#<number>`; write `None` when "
                                               "there are none.")
                elif int(match.group(1)) not in numbers:
                    numbers.append(int(match.group(1)))
    for number in sorted({int(n) for n in SOURCE_ISSUE_INPUT.findall(text)} - set(numbers)):
        _error(errors, path, None, f"The input names source issue #{number} but `**Source issues**:` does not "
                                   f"list it; add `#{number}` to that field.")
    return numbers


def parse_spec(folder, root, known_ids=()):
    """Facts and per-spec errors for one spec folder."""
    spec_id = folder.name
    spec_path = folder / "spec.md"
    path = spec_path.relative_to(root).as_posix()
    errors, warnings = [], []
    facts = {"id": spec_id, "path": folder.relative_to(root).as_posix(), "title": None, "status": None,
             "source_issues": [], "dependencies": [], "supersedes": [], "errors": errors, "warnings": warnings}
    if not SPEC_ID.match(spec_id):
        _error(errors, path, None, f"Folder name `{spec_id}` is not a spec ID (YYYYMMDD-HHMMSS-name).")
    text = _strip_comments(_read(spec_path))
    lines = _lines(text)
    sections, headings = _sections(lines)

    title = next((h[2] for h in headings if h[1] == 1), None)
    if title is None:
        _error(errors, path, None, "Missing the `# Feature Specification: <title>` heading.")
    else:
        facts["title"] = title[len(TITLE_PREFIX):].strip() if title.startswith(TITLE_PREFIX) else title

    status = STATUS_LINE.search(text)
    if status is None:
        _error(errors, path, None, "Missing the `**Status**:` field.")
    elif status.group(1) not in STATUSES:
        line = text[:status.start()].count("\n") + 1
        _error(errors, path, line, f"Status `{status.group(1)}` must be one of {', '.join(STATUSES)}.")
    else:
        facts["status"] = status.group(1)

    facts["source_issues"] = _source_issues(text, path, errors)

    excluded = set()
    dependencies = sections.get("Dependencies", [])
    if not dependencies:
        _error(errors, path, None, "Missing the `## Dependencies` section; write `None` when there are none.")
    elif len(dependencies) > 1:
        _error(errors, path, dependencies[1][0] + 1, "`## Dependencies` appears more than once.")
    else:
        start, end = dependencies[0]
        block = _entries_block(lines, start, end, headings)
        facts["dependencies"] = _parse_entries(block, ENTRY, path, errors, "Dependencies", True)
        excluded.update(range(start + 1, end + 1))

    supersedes = sections.get("Supersedes", [])
    if len(supersedes) > 1:
        _error(errors, path, supersedes[1][0] + 1, "`## Supersedes` appears more than once.")
    elif supersedes:
        start, end = supersedes[0]
        block = _entries_block(lines, start, end, headings)
        facts["supersedes"] = _parse_entries(block, SUPERSEDES_ENTRY, path, errors, "Supersedes", False)
        excluded.update(range(start + 1, end + 1))
    excluded.update(number for number, (line, _) in enumerate(lines, 1) if SUPERSEDED_NOTE.search(line))

    for key in ("dependencies", "supersedes"):
        for entry in facts[key]:
            if entry["id"] == spec_id:
                _error(errors, path, entry["line"], f"A spec cannot list itself in `## {key.title()}`.")

    facts["artifacts"] = {name: (folder / name).is_file() for name in ("spec.md", "plan.md", "tasks.md")}
    facts["tasks"] = _count_tasks(folder / "tasks.md")
    facts["workflow_tasks"] = _workflow_tasks(folder / "tasks.md")
    facts["checklists"] = _checklists(folder, root)
    facts["clarifications"] = _clarifications(folder, root)
    facts["references"] = _references(folder, root, spec_id, known_ids, excluded)
    return facts


def _spec_folders(root):
    base = root / SPECS_DIR
    if not base.is_dir():
        return []
    return sorted(p for p in base.iterdir() if p.is_dir() and (p / "spec.md").is_file())


def _find_cycles(edges):
    cycles, state, stack = [], {}, []

    def visit(node):
        state[node] = "active"
        stack.append(node)
        for target in edges.get(node, []):
            if state.get(target) == "active":
                cycles.append(stack[stack.index(target):] + [target])
            elif target not in state:
                visit(target)
        stack.pop()
        state[node] = "done"

    for node in sorted(edges):
        if node not in state:
            visit(node)
    return cycles


def build_graph(root):
    """Parse every spec and apply the cross-spec rules."""
    folders = _spec_folders(root)
    known = {f.name for f in folders}
    specs = {f.name: parse_spec(f, root, known) for f in folders}

    superseded_by = {}
    for spec in specs.values():
        for entry in spec["supersedes"]:
            superseded_by.setdefault(entry["id"], []).append(spec["id"])
    for spec in specs.values():
        spec["superseded_by"] = sorted(superseded_by.get(spec["id"], []))
        path = f"{spec['path']}/spec.md"
        if len(spec["superseded_by"]) > 1:
            _error(spec["errors"], path, None,
                   f"Superseded by more than one spec: {', '.join(spec['superseded_by'])}.")

    for spec in specs.values():
        path = f"{spec['path']}/spec.md"
        for entry in spec["supersedes"]:
            target = specs.get(entry["id"])
            if target is None:
                _error(spec["errors"], path, entry["line"], f"Superseded spec `{entry['id']}` does not exist.")
            elif target["status"] == "Implemented":
                _error(spec["errors"], path, entry["line"],
                       f"`{entry['id']}` is already implemented and cannot be superseded; remove "
                       "`## Supersedes` and treat this spec as a change to it.")
        declared = {entry["id"] for entry in spec["dependencies"]}
        for entry in spec["dependencies"]:
            target = specs.get(entry["id"])
            if target is None:
                _error(spec["errors"], path, entry["line"], f"Dependency `{entry['id']}` does not exist.")
            elif target["superseded_by"]:
                _error(spec["errors"], path, entry["line"],
                       f"Dependency `{entry['id']}` is superseded; depend on "
                       f"`{target['superseded_by'][0]}` instead.")
        superseded_here = {entry["id"] for entry in spec["supersedes"]}
        undeclared = {}
        for reference in spec["references"]:
            target = reference["id"]
            if target in declared or target in superseded_here or specs[target]["superseded_by"]:
                continue
            undeclared.setdefault(target, []).append(reference)
        spec["undeclared"] = [{"id": k, "title": specs[k]["title"], "references": v}
                              for k, v in sorted(undeclared.items())]
        for item in spec["undeclared"]:
            first = item["references"][0]
            _error(spec["errors"], first["file"], first["line"],
                   f"References `{item['id']}` without declaring it in `## Dependencies`; add "
                   f"`- [{item['title']}](../{item['id']}/spec.md): <what is needed>`.")
        referenced = {r["id"] for r in spec["references"]}
        for entry in spec["dependencies"]:
            if entry["id"] in specs and entry["id"] not in referenced:
                spec["warnings"].append({"file": path, "line": entry["line"],
                                         "message": f"Dependency `{entry['id']}` is never referenced elsewhere "
                                                    "in this spec's folder."})

    edges = {s["id"]: [e["id"] for e in s["dependencies"] if e["id"] in specs] for s in specs.values()}
    for kind, graph in (("Dependencies", edges),
                        ("Supersedes", {s["id"]: [e["id"] for e in s["supersedes"] if e["id"] in specs]
                                        for s in specs.values()})):
        for cycle in _find_cycles(graph):
            for spec_id in set(cycle):
                _error(specs[spec_id]["errors"], f"{specs[spec_id]['path']}/spec.md", None,
                       f"`## {kind}` form a loop: {' -> '.join(cycle)}.")

    for spec in specs.values():
        spec["checks"] = ready_checks(spec)
    return specs


def ready_checks(spec, include_errors=True):
    """Deterministic checks a spec must pass before it counts as ready, as failure messages."""
    failures = []
    for name, present in spec["artifacts"].items():
        if not present:
            failures.append(f"`{name}` is missing.")
    if spec["clarifications"]:
        places = ", ".join(f"{c['file']}:{c['line']}" for c in spec["clarifications"][:5])
        failures.append(f"{len(spec['clarifications'])} open clarification marker(s): {places}.")
    for checklist in spec["checklists"]:
        if checklist["unchecked"]:
            failures.append(f"`{checklist['file']}` has {checklist['unchecked']} unchecked item(s).")
    if include_errors and spec["errors"]:
        failures.append(f"{len(spec['errors'])} spec error(s); run `specs.py check`.")
    return failures


def resolve_feature_dir(root, argument=None):
    value = argument or os.environ.get("SPECIFY_FEATURE_DIRECTORY")
    if not value:
        try:
            value = json.loads(_read(root / ".specify" / "feature.json")).get("feature_directory")
        except (OSError, ValueError, AttributeError):
            value = None
    if not value:
        return None
    folder = Path(value)
    return (folder if folder.is_absolute() else root / folder).resolve()


def _git(root, *args):
    result = subprocess.run(["git", *args], cwd=root, capture_output=True, text=True,
                            encoding="utf-8", errors="replace", check=False)
    return result.returncode, result.stdout.strip()


def publishing_blockers(spec, root):
    blockers, warnings = [], []
    if spec["status"] != "Ready":
        blockers.append(f"Status is `{spec['status']}`; set `**Status**: Ready` when the spec is finished.")
    code, changes = _git(root, "status", "--porcelain", "--", spec["path"])
    if code != 0:
        blockers.append("Git state could not be read; is this a git repository?")
        return blockers, warnings
    if changes:
        blockers.append(f"`{spec['path']}` has uncommitted changes.")
    code, upstream = _git(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}")
    if code != 0:
        blockers.append("The current branch has no upstream; push it to GitHub.")
        return blockers, warnings
    _, ahead = _git(root, "log", "--oneline", f"{upstream}..HEAD", "--", spec["path"])
    if ahead:
        blockers.append(f"`{spec['path']}` has commits not pushed to `{upstream}`.")
    _, default = _git(root, "symbolic-ref", "--short", "refs/remotes/origin/HEAD")
    if default and upstream != default:
        warnings.append(f"Upstream is `{upstream}`; Spec Kit sync only reads `{default}`.")
    return blockers, warnings


def runner(environ=os.environ):
    """`github` inside GitHub Actions, where the workflows own the branch, status and labels."""
    return "github" if environ.get("GITHUB_ACTIONS") == "true" else "local"


def readiness(root, folder, environ=os.environ):
    specs = build_graph(root)
    spec = specs.get(folder.name)
    if spec is None:
        return None
    blockers = ready_checks(spec, include_errors=False)
    blockers.extend(f"{e['file']}{':' + str(e['line']) if e['line'] else ''}: {e['message']}"
                    for e in spec["errors"])
    if spec["superseded_by"]:
        blockers.append(f"Superseded by `{spec['superseded_by'][0]}`; implement that spec instead.")
    tasks = spec["tasks"]
    if tasks is not None and tasks["done"] + tasks["open"] == 0:
        blockers.append("`tasks.md` contains no tasks.")
    github = []
    if spec["workflow_tasks"]:
        github.append(f"{', '.join(spec['workflow_tasks'])} change `{WORKFLOWS_PATH}`, which GitHub implementation "
                      "cannot push; implement this spec locally.")
    where = runner(environ)
    if where == "github":
        # The implement workflow owns the spec branch and status; only what it cannot do blocks it.
        blockers.extend(github)
        publish, warnings = [], []
    else:
        publish, warnings = publishing_blockers(spec, root)
    warnings.extend(f"{w['file']}:{w['line']}: {w['message']}" for w in spec["warnings"])
    return {"spec": spec["id"], "title": spec["title"], "path": spec["path"], "status": spec["status"],
            "runner": where, "ready": not blockers and not publish, "spec_blockers": blockers,
            "github_blockers": github, "publishing_blockers": publish, "warnings": warnings,
            "dependencies": spec["dependencies"], "undeclared": spec["undeclared"]}


def set_status(folder, value):
    if value not in STATUSES:
        raise ValueError(f"Status must be one of {', '.join(STATUSES)}.")
    path = folder / "spec.md"
    raw = path.read_bytes().decode("utf-8")
    updated, count = STATUS_LINE.subn(lambda m: f"**Status**: {value}" + ("\r" if m.group().endswith("\r") else ""),
                                      raw, count=1)
    if count == 0:
        raise ValueError(f"{path} has no `**Status**:` field.")
    path.write_bytes(updated.encode("utf-8"))


def _print(data):
    sys.stdout.write(json.dumps(data, indent=2) + "\n")


def _format(item):
    location = item["file"] + (f":{item['line']}" if item["line"] else "")
    return f"{location}: {item['message']}"


def main(argv):
    root = Path.cwd()
    command = argv[0] if argv else "check"
    if command in ("parse", "ready", "status"):
        folder = resolve_feature_dir(root, argv[1] if len(argv) > 1 else None)
        if folder is None or not (folder / "spec.md").is_file():
            _print({"status": "error", "error": "No feature directory with a spec.md was found; pass one or set "
                                                "SPECIFY_FEATURE_DIRECTORY."})
            return 1
        if command == "status":
            if len(argv) < 3:
                _print({"status": "error", "error": "Usage: specs.py status FEATURE_DIR VALUE"})
                return 1
            try:
                set_status(folder, argv[2])
            except ValueError as error:
                _print({"status": "error", "error": str(error)})
                return 1
            _print({"status": "ok", "spec": folder.name, "value": argv[2]})
            return 0
        if command == "ready":
            result = readiness(root, folder)
            _print(result)
            return 0 if result["ready"] else 1
        spec = dict(build_graph(root)[folder.name], runner=runner())
        _print(spec)
        return 1 if spec["errors"] else 0
    if command in ("graph", "check"):
        specs = build_graph(root)
        errors = [e for s in specs.values() for e in s["errors"]]
        if command == "graph":
            _print({"status": "error" if errors else "ok", "specs": specs})
            return 1 if errors else 0
        for spec in specs.values():
            for item in spec["warnings"]:
                print(f"warning: {_format(item)}")
            for item in spec["errors"]:
                print(f"error: {_format(item)}")
        print(f"{len(specs)} spec(s) checked, {len(errors)} error(s).")
        return 1 if errors else 0
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
