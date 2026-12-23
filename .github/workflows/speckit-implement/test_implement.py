import importlib.util
import os
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("implement", ROOT / "implement.py")
implement = importlib.util.module_from_spec(spec)
spec.loader.exec_module(implement)
tasks = sys.modules["tasks"]

TASKS = "# Tasks\r\n\r\n## Phase 1: Setup\r\n\r\n- [X] T001 Create it\r\n- [ ] T002 Test it\r\n"


class DecideTests(unittest.TestCase):
    def test_tasks_first_then_converge_then_test(self):
        self.assertEqual(("task", "T002"), implement.decide_action(["T002", "T003"], True, 0))
        self.assertEqual(("converge", "converge"), implement.decide_action([], False, 2))
        self.assertEqual("stop", implement.decide_action([], False, 3)[0])
        self.assertEqual("test", implement.decide_action([], True, 0)[0])

    def test_failed_push_counts_as_agent_failure(self):
        self.assertTrue(implement.agent_succeeded("success", "skipped"))
        self.assertTrue(implement.agent_succeeded("success", "success"))
        self.assertFalse(implement.agent_succeeded("success", "failure"))
        self.assertFalse(implement.agent_succeeded("failure", "skipped"))

    def test_requires_default_workflow_ref_and_spec_branch_input(self):
        with patch.dict(os.environ, {"DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                                     "BRANCH": "specs/example"}, clear=True):
            implement.validate_target()
        with patch.dict(os.environ, {"DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "specs/example",
                                     "BRANCH": "specs/example"}, clear=True):
            with self.assertRaisesRegex(ValueError, "must run from `main`"):
                implement.validate_target()
        with patch.dict(os.environ, {"DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                                     "BRANCH": "main"}, clear=True):
            with self.assertRaisesRegex(ValueError, "not a valid spec branch"):
                implement.validate_target()

    def test_reviews_request_only_copilot(self):
        class FakeGitHub:
            repository = "o/r"

            def __init__(self, copilot_available):
                self.copilot_available, self.requested = copilot_available, []

            def request_reviews(self, number, reviewers, log):
                available = [r for r in reviewers if self.copilot_available or "copilot" not in r]
                self.requested += available
                return available

            def get(self, path):
                return {"assignees": [{"login": "alice", "type": "User"}]}

        values = {"ISSUE": "7", "BRANCH": "specs/example", "PULL_REQUEST": "9"}
        for available, expected in ((True, [implement.COPILOT_REVIEWER]), (False, [])):
            fake = FakeGitHub(available)
            with patch.dict(os.environ, values, clear=True):
                implement.Run(fake).request_reviews()
            self.assertEqual(expected, fake.requested)

    def test_next_run_dispatches_on_default_branch_with_spec_branch_input(self):
        class FakeGitHub:
            repository = "o/r"

            def __init__(self):
                self.dispatch_args = None

            def dispatch(self, *args):
                self.dispatch_args = args

        fake = FakeGitHub()
        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main",
                  "CONVERGED": "false", "CONVERGE_ROUND": "0", "FIX_ROUND": "0"}
        with patch.dict(os.environ, values, clear=True), patch.object(implement, "tasks_text", return_value=""):
            run = implement.Run(fake)
            run.next()
        workflow, ref, inputs = fake.dispatch_args
        self.assertEqual(("speckit-implement.yml", "main"), (workflow, ref))
        self.assertEqual("specs/example", inputs["branch"])

    def test_failed_block_jobs_reads_one_stage_without_the_changes_job(self):
        class FakeGitHub:
            def paginate(self, path, key):
                return [{"name": name, "conclusion": conclusion} for name, conclusion in [
                    ("test / changes", "failure"), ("test / client", "failure"),
                    ("test / platform", "failure"), ("test / staff", "success"),
                    ("proof / client", "success"), ("proof / platform", "failure")]]

        with patch.dict(os.environ, {"GITHUB_RUN_ID": "1"}, clear=True):
            self.assertEqual(["client", "platform"], sorted(implement.failed_block_jobs(FakeGitHub(), "test")))
            self.assertEqual(["platform"], sorted(implement.failed_block_jobs(FakeGitHub(), "proof")))


class TasksTests(unittest.TestCase):
    def test_appends_a_new_phase_once_and_keeps_line_endings(self):
        text, ids = tasks.append(TASKS, "Test fixes", ["Fix `platform`"])
        text, more = tasks.append(text, "Test fixes", ["Fix `client`"])
        self.assertEqual((["T003"], ["T004"]), (ids, more))
        self.assertEqual(1, text.count("## Phase 2: Test fixes"))
        self.assertTrue(text.endswith("- [ ] T003 Fix `platform`\r\n- [ ] T004 Fix `client`\r\n"))
        self.assertEqual(["T002", "T003", "T004"], tasks.open_tasks(text))


if __name__ == "__main__":
    unittest.main()
