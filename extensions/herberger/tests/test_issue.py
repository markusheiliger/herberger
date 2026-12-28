import importlib.util
import json
import subprocess
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("issue", ROOT / "scripts/issue.py")
issue = importlib.util.module_from_spec(spec)
sys.modules["issue"] = issue
spec.loader.exec_module(issue)

BODY = """## Tracking

- **Deferred**: quarantined keyboard test.

## Spec input

### Problem
Browser tests fail intermittently.

### Open questions
None.
"""


def viewer(body=BODY, code=0, state="OPEN"):
    calls = []

    def view(arguments):
        calls.append(arguments)
        out = json.dumps({"number": 12, "url": "https://github.com/o/r/issues/12", "title": "Flaky tests",
                          "state": state, "body": body})
        return subprocess.CompletedProcess(arguments, code, out if code == 0 else "", "not found" if code else "")
    return view, calls


class IssueTests(unittest.TestCase):
    def test_only_a_single_issue_reference_resolves(self):
        self.assertEqual(["12"], issue.parse_reference(" #12 "))
        self.assertEqual(["12", "--repo", "o/r"], issue.parse_reference("o/r#12"))
        self.assertEqual(["https://github.com/o/r/issues/12"], issue.parse_reference("https://github.com/o/r/issues/12/"))
        for text in ("", "Fix #12 please", "12", "https://github.com/o/r/pull/12"):
            self.assertIsNone(issue.parse_reference(text), text)

    def test_spec_input_section_becomes_the_description_with_its_source(self):
        view, calls = viewer()
        result = issue.resolve("#12", view)
        self.assertEqual(("resolved", True, [["12"]]), (result["status"], result["has_spec_input"], calls))
        description = result["feature_description"]
        self.assertTrue(description.startswith("Source issue: https://github.com/o/r/issues/12\n\n### Problem"))
        self.assertIn("### Open questions\nNone.", description)
        self.assertNotIn("Tracking", description)

    def test_body_without_spec_input_is_used_whole(self):
        view, _ = viewer(body="Tests are flaky.")
        result = issue.resolve("#12", view)
        self.assertFalse(result["has_spec_input"])
        self.assertTrue(result["feature_description"].endswith("Tests are flaky."))

    def test_description_text_is_skipped_and_gh_failures_are_errors(self):
        view, calls = viewer()
        self.assertEqual("skip", issue.resolve("Make tests deterministic", view)["status"])
        self.assertEqual([], calls)
        view, _ = viewer(code=1)
        result = issue.resolve("#12", view)
        self.assertEqual("error", result["status"])
        self.assertIn("not found", result["error"])


if __name__ == "__main__":
    unittest.main()
