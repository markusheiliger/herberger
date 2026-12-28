import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, ROOT / path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


specs = load("specs", "scripts/specs.py")

PLATFORM = "20261221-210832-platform"
LAYOUT = "20261221-190308-layout"
OLD = "20261216-221706-old"


def write_spec(root, spec_id, dependencies="None", status="Draft", extra="", tasks=None, files=None, header=""):
    folder = root / "specs" / spec_id
    folder.mkdir(parents=True)
    (folder / "spec.md").write_bytes(
        (f"# Feature Specification: {spec_id}\r\n\r\n**Status**: {status}\r\n{header}\r\n"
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

    def test_parses_source_issues_and_requires_the_input_issue(self):
        write_spec(self.root, LAYOUT, header="**Source issues**: #9, #12, #9\r\n")
        write_spec(self.root, PLATFORM, header="**Source issues**: None\r\n**Input**: Source issue: "
                                               "https://github.com/o/r/issues/7\r\n")
        write_spec(self.root, OLD, header="**Source issues**: 9\r\n")
        graph = specs.build_graph(self.root)
        self.assertEqual(([9, 12], []), (graph[LAYOUT]["source_issues"], graph[LAYOUT]["errors"]))
        self.assertTrue(any("source issue #7" in e["message"] for e in graph[PLATFORM]["errors"]))
        self.assertTrue(any("must be `#<number>`" in e["message"] for e in graph[OLD]["errors"]))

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

    def test_open_tasks_changing_workflow_files_need_local_implementation(self):
        write_spec(self.root, LAYOUT, tasks=(
            "- [X] T001 Create `.github/workflows/old.yml`\n- [ ] T002 Add `src/client/actions/build/action.yml`\n"
            "- [ ] T003 Edit `.github/workflows/build-and-test.yml`\n"))
        self.assertEqual(["T003"], specs.build_graph(self.root)[LAYOUT]["workflow_tasks"])

    def test_readiness_on_github_skips_publishing_and_blocks_on_workflow_tasks(self):
        write_spec(self.root, LAYOUT, status="Draft", tasks="- [ ] T001 Add `src/client/x.cs`\n",
                   files={"plan.md": ""})
        folder = self.root / "specs" / LAYOUT
        github = specs.readiness(self.root, folder, environ={"GITHUB_ACTIONS": "true"})
        self.assertEqual(("github", True, []), (github["runner"], github["ready"], github["publishing_blockers"]))
        local = specs.readiness(self.root, folder, environ={})
        self.assertEqual("local", local["runner"])
        self.assertFalse(local["ready"])
        (folder / "tasks.md").write_text("- [ ] T001 Edit `.github/workflows/x.yml`\n", encoding="utf-8")
        github = specs.readiness(self.root, folder, environ={"GITHUB_ACTIONS": "true"})
        self.assertFalse(github["ready"])
        self.assertTrue(any("T001" in b for b in github["spec_blockers"]))

    def test_readiness_leaves_an_implemented_spec_to_the_status_step(self):
        write_spec(self.root, LAYOUT, status="Implemented", tasks="- [X] T001\n", files={"plan.md": ""})
        result = specs.readiness(self.root, self.root / "specs" / LAYOUT, environ={})
        self.assertEqual([], result["spec_blockers"])
        self.assertTrue(any("`Implemented`" in b for b in result["publishing_blockers"]))


if __name__ == "__main__":
    unittest.main()
