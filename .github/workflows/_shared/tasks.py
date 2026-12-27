"""Read and append Spec Kit tasks in a spec's tasks.md. Standard library only."""

import re

TASK = re.compile(r"^- \[( |x|X)\] (T(\d+))\b", re.MULTILINE)
TASK_LINE = re.compile(r"^- \[( |x|X)\] (T\d+)\b[ \t]*(.*)$", re.MULTILINE)
PHASE = re.compile(r"^## Phase (\d+)\b[^\n]*$", re.MULTILINE)
SECTION = re.compile(r"^## ", re.MULTILINE)


def open_tasks(text):
    return [m.group(2) for m in TASK.finditer(text) if m.group(1) == " "]


def phases(text):
    """[(number, title, [(task ID, done, description)])] for each `## Phase N` section, in file order.
    A phase ends at the next `## ` heading."""
    body = text.replace("\r\n", "\n")
    result = []
    for match in PHASE.finditer(body):
        following = SECTION.search(body, match.end())
        section = body[match.end():following.start() if following else len(body)]
        items = [(task.group(2), task.group(1) != " ", task.group(3).strip()) for task in TASK_LINE.finditer(section)]
        result.append((int(match.group(1)), match.group(0)[3:].strip(), items))
    return result


def current_phase(text):
    """The first phase with an unchecked task, or None."""
    return next((phase for phase in phases(text) if any(not done for _, done, _ in phase[2])), None)


def next_id(text):
    numbers = [int(m.group(3)) for m in TASK.finditer(text)]
    width = max([len(m.group(3)) for m in TASK.finditer(text)] or [3])
    return f"T{(max(numbers) if numbers else 0) + 1:0{width}d}"


def append(text, phase_title, descriptions, reuse=True):
    """Append tasks under `## Phase N: <phase_title>`, reusing it when it is the last phase and `reuse`.

    Returns (new text, list of task IDs). Keeps the file's line endings.
    """
    newline = "\r\n" if "\r\n" in text else "\n"
    body = text.replace("\r\n", "\n").rstrip("\n")
    phases = list(PHASE.finditer(body))
    last = phases[-1] if phases else None
    if not (reuse and last and last.group(0).endswith(f": {phase_title}")):
        number = int(last.group(1)) + 1 if last else 1
        body += f"\n\n## Phase {number}: {phase_title}\n"
    ids = []
    for description in descriptions:
        task_id = next_id(body)
        ids.append(task_id)
        body += f"\n- [ ] {task_id} {description}"
    return (body + "\n").replace("\n", newline), ids
