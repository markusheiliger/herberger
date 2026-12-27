import importlib.util
import json
import os
import subprocess
import unittest
from contextlib import chdir
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("changes", ROOT / "changes.py")
changes = importlib.util.module_from_spec(spec)
spec.loader.exec_module(changes)

KNOWN = ["client", "platform", "staff"]


class ChangesTests(unittest.TestCase):
    def test_selects_by_value(self):
        self.assertEqual(KNOWN, changes.select("*", KNOWN, lambda: []))
        self.assertEqual(["client", "platform"], changes.select(" platform, client ", KNOWN, lambda: []))
        self.assertEqual(["staff"], changes.select("", KNOWN, lambda: ["src/staff/sdk/a.cs", "README.md"]))
        with self.assertRaises(ValueError):
            changes.select("platfrom", KNOWN, lambda: [])

    def test_shared_changes_run_every_block(self):
        self.assertEqual(KNOWN, changes.affected(["src/shared/platform-api/openapi.yaml"], KNOWN))
        self.assertEqual(KNOWN, changes.affected(["global.json"], KNOWN))
        self.assertEqual([], changes.affected(["specs/x/spec.md", ".github/workflows/sync.yml"], KNOWN))

    def test_summary_lists_the_same_resolved_blocks_as_the_build_jobs(self):
        repo = ROOT.parent.parent.parent
        cases = [
            ("*", [], changes.blocks(repo)),
            ("?", ["src/staff/sdk/a.cs", "src/client/sdk/b.cs"], ["client", "staff"]),
            ("staff, client, staff", [], ["client", "staff"]),
            ("?", ["README.md"], []),
        ]
        for value, changed, expected in cases:
            with self.subTest(value=value, changed=changed), TemporaryDirectory() as directory:
                output = Path(directory) / "output"
                summary = Path(directory) / "summary.md"
                env = {"BLOCKS": value, "GITHUB_OUTPUT": str(output), "GITHUB_STEP_SUMMARY": str(summary)}
                with chdir(repo), patch.dict(os.environ, env, clear=True), patch.object(
                    changes, "git_changed", return_value=changed
                ):
                    self.assertEqual(0, changes.main())
                self.assertEqual(expected, json.loads(output.read_text(encoding="utf-8").removeprefix("blocks=")))
                title = " | ".join(expected) or "No blocks"
                self.assertEqual(f"## Build and Test - {title}\n\n", summary.read_text(encoding="utf-8"))

    def test_target_branch_compares_to_default_branch_and_fetches_it(self):
        result = subprocess.CompletedProcess([], 0, "src/platform/app.cs\n")
        with patch.object(changes.subprocess, "run", side_effect=[None, result]) as run:
            paths = changes.git_changed("workflow_call", {}, "main", "specs/example")
        self.assertEqual(["src/platform/app.cs"], paths)
        self.assertEqual(["git", "fetch", "--no-tags", "origin",
                          "+refs/heads/specs/example:refs/remotes/origin/specs/example"],
                         run.call_args_list[0].args[0])
        self.assertEqual(["git", "diff", "--name-only", "origin/main...origin/specs/example"],
                         run.call_args_list[1].args[0])

    def test_target_commit_is_compared_instead_of_the_branch_tip(self):
        sha = "a" * 40
        result = subprocess.CompletedProcess([], 0, "src/client/app.ts\n")
        with patch.object(changes.subprocess, "run", side_effect=[None, result]) as run:
            self.assertEqual(["src/client/app.ts"], changes.git_changed("workflow_call", {}, "main", "specs/example", sha))
        self.assertEqual(["git", "diff", "--name-only", f"origin/main...{sha}"], run.call_args_list[1].args[0])
        with self.assertRaises(ValueError):
            changes.git_changed("workflow_call", {}, "main", "specs/example", "HEAD~1")

    def test_rejects_non_spec_target_branch(self):
        with self.assertRaises(ValueError):
            changes.git_changed("workflow_call", {}, "main", "main")

    def test_every_block_has_a_job_and_its_actions(self):
        repo = ROOT.parent.parent.parent
        workflow = (repo / ".github/workflows/build.yml").read_text(encoding="utf-8")
        self.assertEqual([], sorted(set(changes.blocks(repo)) - changes.jobs(workflow)))
        self.assertEqual([], changes.missing_actions(repo, changes.blocks(repo)))


if __name__ == "__main__":
    unittest.main()
