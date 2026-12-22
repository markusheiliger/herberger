"""Read and append Spec Kit tasks in a spec's tasks.md. Standard library only."""

import re

TASK = re.compile(r"^- \[( |x|X)\] (T(\d+))\b", re.MULTILINE)
PHASE = re.compile(r"^## Phase (\d+)\b[^\n]*$", re.MULTILINE)


def open_tasks(text):
    return [m.group(2) for m in TASK.finditer(text) if m.group(1) == " "]


def next_id(text):
    numbers = [int(m.group(3)) for m in TASK.finditer(text)]
    width = max([len(m.group(3)) for m in TASK.finditer(text)] or [3])
    return f"T{(max(numbers) if numbers else 0) + 1:0{width}d}"


def append(text, phase_title, descriptions):
    """Append tasks under `## Phase N: <phase_title>`, reusing it when it is the last phase.

    Returns (new text, list of task IDs). Keeps the file's line endings.
    """
    newline = "\r\n" if "\r\n" in text else "\n"
    body = text.replace("\r\n", "\n").rstrip("\n")
    phases = list(PHASE.finditer(body))
    last = phases[-1] if phases else None
    if not (last and last.group(0).endswith(f": {phase_title}")):
        number = int(last.group(1)) + 1 if last else 1
        body += f"\n\n## Phase {number}: {phase_title}\n"
    ids = []
    for description in descriptions:
        task_id = next_id(body)
        ids.append(task_id)
        body += f"\n- [ ] {task_id} {description}"
    return (body + "\n").replace("\n", newline), ids
