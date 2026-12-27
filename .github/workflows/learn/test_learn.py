import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import learn  # noqa: E402

SHA = "a" * 40
VALID = """# Project learnings

<!-- learned-through: {sha} -->

Intro.

## Clarify

- **If** a requirement says "immediately", **then** ask for the maximum delay.

## Plan

### Diagnostics
- **If** a feature exports logs or traces, **then** record which fields each channel may
  contain.

## Tasks

## Analyze

<!-- - not a guidance -->
"""


def git(cwd, *args):
    return subprocess.run(["git", *args], cwd=cwd, check=True, capture_output=True, text=True).stdout.strip()


def commit(cwd, files, message):
    for path, text in files.items():
        target = Path(cwd, path)
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8", newline="\n")
    git(cwd, "add", "-A")
    git(cwd, "commit", "-q", "-m", message)
    return git(cwd, "rev-parse", "HEAD")


class InRepo(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.origin = Path(self.temp.name, "origin.git")
        self.repo = Path(self.temp.name, "repo")
        git(self.temp.name, "init", "-q", "--bare", "-b", "main", str(self.origin))
        git(self.temp.name, "clone", "-q", str(self.origin), str(self.repo))
        git(self.repo, "config", "user.name", "t")
        git(self.repo, "config", "user.email", "t@example.com")
        git(self.repo, "checkout", "-q", "-b", "main")
        cwd = os.getcwd()
        os.chdir(self.repo)
        self.addCleanup(os.chdir, cwd)


class Watermark(unittest.TestCase):
    def test_reads_and_replaces_the_marker(self):
        text = VALID.format(sha=SHA)
        self.assertEqual(learn.watermark(text), SHA)
        self.assertEqual(learn.watermark(learn.set_watermark(text, "b" * 40)), "b" * 40)
        self.assertEqual(learn.set_watermark(text, "b" * 40).count("learned-through"), 1)

    def test_adds_the_marker_below_the_title(self):
        text = learn.set_watermark("# Project learnings\n\n## Clarify\n", SHA)
        self.assertEqual(text.split("\n")[:3], ["# Project learnings", "", f"<!-- learned-through: {SHA} -->"])


class ContentProblems(unittest.TestCase):
    def test_valid_guidance_and_the_template_pass(self):
        self.assertEqual(learn.content_problems(VALID.format(sha=SHA), {"herberger-platform"}), [])
        template = Path(__file__).resolve().parents[3] / "presets/learnings/templates/project-learnings-template.md"
        self.assertEqual(learn.content_problems(template.read_text(encoding="utf-8")), [])

    def test_rejects_missing_or_extra_sections(self):
        text = VALID.format(sha=SHA).replace("## Tasks\n", "## Tasks\n\n## Implement\n")
        self.assertTrue(any("sections" in p for p in learn.content_problems(text)))

    def test_rejects_items_that_are_not_if_then(self):
        text = VALID.format(sha=SHA).replace("## Tasks\n", "## Tasks\n\n- Always add tests.\n")
        self.assertTrue(any("`## Tasks`" in p for p in learn.content_problems(text)))

    def test_rejects_spec_references(self):
        for reference in ("20261221-210832", "specs/x", "T123", "FR-003", "SC-2", "OD1", "Phase 12",
                          "the herberger-platform spec"):
            text = VALID.format(sha=SHA).replace("maximum delay", f"maximum delay ({reference})")
            with self.subTest(reference=reference):
                self.assertTrue(learn.content_problems(text, {"herberger-platform"}))


class SourcesSince(InRepo):
    def test_full_incremental_and_rewritten_history(self):
        first = commit(self.repo, {"specs/20260101-000000-a-b/learnings.md": "a",
                                   "specs/20260101-000000-a-b/spec.md": "s",
                                   "README.md": "r"}, "one")
        self.assertEqual(learn.sources_since(None, first), [("specs/20260101-000000-a-b/learnings.md", "new")])
        second = commit(self.repo, {"specs/20260101-000000-a-b/learnings.md": "a2",
                                    "specs/20260102-000000-c/learnings.md": "c",
                                    "specs/20260101-000000-a-b/spec.md": "s2"}, "two")
        self.assertEqual(sorted(learn.sources_since(first, second)),
                         [("specs/20260101-000000-a-b/learnings.md", "changed"),
                          ("specs/20260102-000000-c/learnings.md", "new")])
        self.assertEqual(learn.sources_since(second, second), [])
        self.assertEqual(learn.spec_slugs(second), {"a-b"})
        self.assertFalse(learn.is_ancestor("b" * 40, second))


class Run(InRepo):
    def run_learn(self, write):
        out = Path(self.temp.name, "runner")
        env = {"RUNNER_TEMP": str(out), "MODEL": "auto"}

        def agent(command, check):
            write()
            Path(out, "speckit-learn", "result.json").write_text(
                json.dumps({"outcome": "updated", "reason": "r"}), encoding="utf-8")
            return subprocess.CompletedProcess(command, 0)

        with mock.patch.dict(os.environ, env), mock.patch.object(learn.subprocess, "run",
                                                                 side_effect=self.dispatch(agent)):
            code = learn.run()
        return code, out / "speckit-learn"

    @staticmethod
    def dispatch(agent):
        real = subprocess.run

        def run(command, *args, **kwargs):
            if command and command[0] == "copilot":
                return agent(command, kwargs.get("check"))
            return real(command, *args, **kwargs)
        return run

    def test_compiles_marks_the_commit_and_publish_pushes_it(self):
        commit(self.repo, {"specs/20260101-000000-a-b/learnings.md": "a"}, "one")
        git(self.repo, "push", "-q", "origin", "main")
        head = git(self.repo, "rev-parse", "HEAD")

        def write():
            Path(learn.TARGET).parent.mkdir(parents=True, exist_ok=True)
            Path(learn.TARGET).write_text(VALID.format(sha=SHA).replace(
                f"<!-- learned-through: {SHA} -->\n", ""), encoding="utf-8")

        code, out = self.run_learn(write)
        self.assertEqual(code, 0)
        self.assertEqual(learn.watermark((out / "learnings.md").read_text(encoding="utf-8")), head)
        Path(learn.TARGET).unlink()
        with mock.patch.dict(os.environ, {"AGENT_OUTPUT": str(out), "DEFAULT_BRANCH": "main"}):
            self.assertEqual(learn.publish(), 0)
        self.assertEqual(git(self.repo, "rev-parse", "HEAD"), git(self.repo, "rev-parse", "origin/main"))
        self.assertEqual(git(self.repo, "show", "--name-only", "--format=", "HEAD"), learn.TARGET)

    def test_fails_when_the_agent_changes_another_file(self):
        commit(self.repo, {"specs/20260101-000000-a-b/learnings.md": "a"}, "one")

        def write():
            Path("README.md").write_text("changed", encoding="utf-8")

        code, out = self.run_learn(write)
        self.assertEqual(code, 1)
        self.assertFalse((out / "learnings.md").exists())

    def test_publish_refuses_when_the_learnings_changed_meanwhile(self):
        base = commit(self.repo, {"specs/20260101-000000-a-b/learnings.md": "a"}, "one")
        commit(self.repo, {learn.TARGET: "edited by hand"}, "two")
        out = Path(self.temp.name, "artifact")
        out.mkdir()
        (out / "base").write_text(base, encoding="utf-8")
        (out / "learnings.md").write_text(VALID.format(sha=base), encoding="utf-8")
        (out / "result.json").write_text(json.dumps({"outcome": "updated", "sources": []}), encoding="utf-8")
        with mock.patch.dict(os.environ, {"AGENT_OUTPUT": str(out), "DEFAULT_BRANCH": "main"}):
            with self.assertRaisesRegex(RuntimeError, "changed on `main`"):
                learn.publish()


if __name__ == "__main__":
    unittest.main()
