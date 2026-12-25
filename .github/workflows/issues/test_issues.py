import importlib.util
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import MagicMock, patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("issues", ROOT / "issues.py")
issues = importlib.util.module_from_spec(spec)
spec.loader.exec_module(issues)


class ConflictTests(unittest.TestCase):
    def test_removes_other_values_of_the_same_group_only(self):
        current = ["speckit:spec", "speckit:implement:local", "speckit:status:ready", "bug"]
        self.assertEqual(["speckit:implement:local"], issues.conflicting("speckit:implement:github", current))
        self.assertEqual(["speckit:status:ready"],
                         issues.conflicting("speckit:status:failed", current + ["speckit:status:failed"]))

    def test_ignores_single_level_and_foreign_labels(self):
        self.assertEqual([], issues.conflicting("speckit:spec", ["speckit:spec", "speckit:status:ready"]))
        self.assertEqual([], issues.conflicting("area:ui", ["area:ui", "area:api"]))


class MainTests(unittest.TestCase):
    def run_main(self, added, on_issue, current, action="labeled", state_reason=None):
        event = {"action": action, "label": {"name": added}, "repository": {"default_branch": "main"},
                 "issue": {"number": 4, "state_reason": state_reason,
                           "labels": [{"name": name} for name in on_issue]}}
        github = MagicMock()
        github.get.return_value = {"labels": [{"name": name} for name in current]}
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "event.json"
            path.write_text(json.dumps(event), encoding="utf-8")
            with patch.dict(os.environ, {"GITHUB_EVENT_PATH": str(path)}, clear=True), \
                    patch.object(issues, "from_env", return_value=github), patch.object(issues, "summary"):
                self.assertEqual(0, issues.main())
        return github

    def test_implement_github_starts_orchestrate_on_the_default_branch(self):
        on_issue = ["speckit:spec", "speckit:status:ready", "speckit:implement:github"]
        github = self.run_main("speckit:implement:github", on_issue, on_issue)
        github.dispatch.assert_called_once_with("orchestrate.yml", "main", {})
        github.set_labels.assert_not_called()

    def test_other_labels_and_a_removed_request_start_nothing(self):
        on_issue = ["speckit:spec", "speckit:status:ready", "speckit:status:failed"]
        github = self.run_main("speckit:status:failed", on_issue, on_issue)
        github.set_labels.assert_called_once_with(4, ["speckit:spec", "speckit:status:failed"])
        github.dispatch.assert_not_called()
        github = self.run_main("speckit:implement:github", ["speckit:implement:github"], ["speckit:spec"])
        github.dispatch.assert_not_called()

    def test_an_issue_closed_as_completed_starts_orchestrate(self):
        github = self.run_main("", [], [], action="closed", state_reason="completed")
        github.dispatch.assert_called_once_with("orchestrate.yml", "main", {})
        github = self.run_main("", [], [], action="closed", state_reason="not_planned")
        github.dispatch.assert_not_called()


if __name__ == "__main__":
    unittest.main()
