import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, ROOT / path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


specs = load("specs", "extensions/herberger/scripts/specs.py")
sync = load("sync", ".github/workflows/speckit-sync/sync.py")

PLATFORM = "20261221-210832-platform"
LAYOUT = "20261221-190308-layout"
OLD = "20261216-221706-old"


def write_spec(root, spec_id, dependencies="None", status="Draft", extra="", tasks=None, files=None):
    folder = root / "specs" / spec_id
    folder.mkdir(parents=True)
    (folder / "spec.md").write_bytes(
        (f"# Feature Specification: {spec_id}\r\n\r\n**Status**: {status}\r\n\r\n"
         f"## Dependencies\r\n\r\n{dependencies}\r\n\r\n{extra}## Requirements\r\n\r\n- FR-001\r\n").encode())
    if tasks is not None:
        (folder / "tasks.md").write_text(tasks, encoding="utf-8")
    for name, text in (files or {}).items():
        (folder / name).write_text(text, encoding="utf-8")


class SpecsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def errors(self, spec_id):
        return [e["message"] for e in specs.build_graph(self.root)[spec_id]["errors"]]

    def test_parses_dependencies_with_crlf_and_comments(self):
        write_spec(self.root, LAYOUT)
        write_spec(self.root, PLATFORM, dependencies=(
            f"<!-- guidance -->\r\n- [Layout](../{LAYOUT}/spec.md): source layout in place"),
            files={"plan.md": f"Uses ../{LAYOUT}/README.md"})
        graph = specs.build_graph(self.root)
        self.assertEqual([], graph[PLATFORM]["errors"])
        self.assertEqual([LAYOUT], [d["id"] for d in graph[PLATFORM]["dependencies"]])

    def test_rejects_missing_section_and_malformed_lines(self):
        folder = self.root / "specs" / LAYOUT
        folder.mkdir(parents=True)
        (folder / "spec.md").write_text("# Feature Specification: Layout\n\n**Status**: Draft\n", encoding="utf-8")
        write_spec(self.root, PLATFORM, dependencies=f"- Layout ../{LAYOUT}/spec.md")
        self.assertTrue(any("Missing the `## Dependencies`" in m for m in self.errors(LAYOUT)))
        self.assertTrue(any("Invalid `## Dependencies` line" in m for m in self.errors(PLATFORM)))

    def test_flags_undeclared_references_but_not_supersedes_or_superseded_specs(self):
        write_spec(self.root, OLD)
        write_spec(self.root, LAYOUT, extra=f"## Supersedes\r\n\r\n- [Old](../{OLD}/spec.md)\r\n\r\n",
                   files={"research.md": f"Replaces specs/{OLD}."})
        write_spec(self.root, PLATFORM, files={"plan.md": f"Builds on specs/{LAYOUT} and specs/{OLD}."})
        self.assertEqual([], self.errors(LAYOUT))
        platform = self.errors(PLATFORM)
        self.assertEqual(1, len(platform))
        self.assertIn(f"References `{LAYOUT}`", platform[0])

    def test_rejects_dependency_on_superseded_spec_and_loops(self):
        write_spec(self.root, OLD)
        write_spec(self.root, LAYOUT, dependencies=f"- [P](../{PLATFORM}/spec.md): x",
                   extra=f"## Supersedes\n\n- [Old](../{OLD}/spec.md)\n\n")
        write_spec(self.root, PLATFORM, dependencies=(
            f"- [L](../{LAYOUT}/spec.md): x\n- [Old](../{OLD}/spec.md): y"))
        platform = self.errors(PLATFORM)
        self.assertTrue(any("is superseded; depend on" in m for m in platform))
        self.assertTrue(any("form a loop" in m for m in platform))

    def test_rejects_superseding_an_implemented_spec(self):
        write_spec(self.root, OLD, status="Implemented", tasks="- [X] T001\n")
        write_spec(self.root, LAYOUT, extra=f"## Supersedes\n\n- [Old](../{OLD}/spec.md)\n\n")
        self.assertTrue(any("already implemented" in m for m in self.errors(LAYOUT)))

    def test_ready_checks_and_set_status_keep_line_endings(self):
        write_spec(self.root, LAYOUT, tasks="- [X] T001\n", files={
            "plan.md": "[NEEDS CLARIFICATION: auth method]", "notes.md": "No [NEEDS CLARIFICATION] markers"})
        spec = specs.build_graph(self.root)[LAYOUT]
        self.assertEqual(1, len(spec["clarifications"]))
        specs.set_status(self.root / "specs" / LAYOUT, "Ready")
        raw = (self.root / "specs" / LAYOUT / "spec.md").read_bytes()
        self.assertIn(b"**Status**: Ready\r\n", raw)
        self.assertNotIn(b"\r\r", raw)


class FakeGitHub:
    def __init__(self, issues, blocked_by=None):
        self.issues, self.blocked_by, self.calls = issues, blocked_by or {}, []

    def paginate(self, path):
        if path.startswith("labels"):
            return [{"name": name} for name in sync.LABELS]
        if path.startswith("issues?"):
            return self.issues
        number = int(path.split("/")[1])
        return [{"id": i} for i in self.blocked_by.get(number, [])]

    def request(self, method, path, data=None):
        self.calls.append((method, path, data))
        return {}, None


def graph_spec(spec_id, status="Draft", dependencies=(), superseded_by=(), tasks=None, checks=()):
    return {"id": spec_id, "path": f"specs/{spec_id}", "title": spec_id, "status": status,
            "dependencies": [{"id": d, "reason": "needed"} for d in dependencies], "supersedes": [],
            "superseded_by": list(superseded_by), "tasks": tasks, "checks": list(checks), "errors": []}


def issue(number, spec_id, labels, state="open"):
    return {"number": number, "id": number * 100, "title": spec_id, "state": state,
            "body": f"<!-- speckit-spec: {spec_id} -->", "labels": [{"name": l} for l in labels]}


class SyncTests(unittest.TestCase):
    context = {"server": "https://github.com", "repository": "o/r", "ref": "main", "sha": "abcdef0"}

    def run_sync(self, graph_specs, issues, blocked_by=None):
        github = FakeGitHub(issues, blocked_by)
        sync.sync(github, {"specs": {s["id"]: s for s in graph_specs}}, self.context, lambda _: None)
        return github.calls

    def patch(self, calls, number):
        return next(d for m, p, d in calls if m == "PATCH" and p == f"issues/{number}")

    def test_mirrors_blocked_by_links_from_dependencies(self):
        calls = self.run_sync([graph_spec(LAYOUT), graph_spec(PLATFORM, dependencies=[LAYOUT])],
                              [issue(1, LAYOUT, ["speckit:spec"]), issue(2, PLATFORM, ["speckit:spec"])],
                              blocked_by={2: [999]})
        self.assertIn(("POST", "issues/2/dependencies/blocked_by", {"issue_id": 100}), calls)
        self.assertIn(("DELETE", "issues/2/dependencies/blocked_by/999", None), calls)

    def test_ready_requires_status_and_passing_checks(self):
        calls = self.run_sync([graph_spec(LAYOUT, status="Ready"),
                               graph_spec(PLATFORM, status="Ready", checks=["`plan.md` is missing."])],
                              [issue(1, LAYOUT, ["speckit:spec"]), issue(2, PLATFORM, ["speckit:spec"])])
        self.assertIn("speckit:status:ready", self.patch(calls, 1)["labels"])
        self.assertIn("speckit:status:draft", self.patch(calls, 2)["labels"])
        self.assertIn("`plan.md` is missing.", self.patch(calls, 2)["body"])

    def test_keeps_implementing_and_closes_implemented_without_local(self):
        calls = self.run_sync(
            [graph_spec(LAYOUT, status="Ready"),
             graph_spec(PLATFORM, status="Implemented", tasks={"done": 3, "open": 0})],
            [issue(1, LAYOUT, ["speckit:spec", "speckit:status:implementing", "bug"]),
             issue(2, PLATFORM, ["speckit:spec", "speckit:status:implementing", "speckit:local"])])
        self.assertNotIn("labels", self.patch(calls, 1))
        implemented = self.patch(calls, 2)
        self.assertEqual(["speckit:spec", "speckit:status:implemented"], implemented["labels"])
        self.assertEqual(("closed", "completed"), (implemented["state"], implemented["state_reason"]))

    def test_closes_superseded_and_reopens_regressed_specs(self):
        calls = self.run_sync(
            [graph_spec(OLD, superseded_by=[LAYOUT]), graph_spec(LAYOUT, status="Ready", tasks={"done": 3, "open": 2})],
            [issue(1, OLD, ["speckit:spec"]),
             issue(2, LAYOUT, ["speckit:spec", "speckit:status:implemented"], state="closed")])
        superseded, reopened = self.patch(calls, 1), self.patch(calls, 2)
        self.assertEqual(("closed", "not_planned"), (superseded["state"], superseded["state_reason"]))
        self.assertTrue(any(m == "POST" and p == "issues/1/comments" for m, p, _ in calls))
        self.assertEqual(("open", "reopened"), (reopened["state"], reopened["state_reason"]))
        self.assertIn("speckit:status:ready", reopened["labels"])


if __name__ == "__main__":
    unittest.main()
