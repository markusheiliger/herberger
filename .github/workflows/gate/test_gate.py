import importlib.util
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("gate_workflow", ROOT / "gate.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
gate = sys.modules["gate"]

HEAD = "a" * 40


class FakeGitHub:
    repository = "o/r"

    def __init__(self, statuses=(), reviews=()):
        self.statuses, self.reviews, self.posted = list(statuses), list(reviews), []

    def get(self, path):
        return {"statuses": [{"context": c, "state": s} for c, s in self.statuses]}

    def paginate(self, path):
        return [{"user": {"login": login}, "state": state, "commit_id": commit} for login, state, commit in self.reviews]

    def spec_issues(self):
        return {"x": {"assignees": [{"login": "alice", "type": "User"}, {"login": "bob", "type": "User"}]}}

    def request(self, method, path, data=None):
        self.posted.append((method, path, data))
        return {}, None


def pull(branch="specs/x", draft=False, repo="o/r"):
    return {"number": 9, "draft": draft, "head": {"ref": branch, "sha": HEAD, "repo": {"full_name": repo}}}


COPILOT = ("copilot-pull-request-reviewer[bot]", "COMMENTED", HEAD)
TESTED = [(gate.TESTED, "success")]


class GateTests(unittest.TestCase):
    def evaluate(self, item=None, **values):
        return gate.evaluate(FakeGitHub(**values), item or pull())

    def test_other_branches_pass(self):
        self.assertEqual("success", self.evaluate(pull(branch="feature/x"))[0])
        self.assertEqual("success", self.evaluate(pull(repo="fork/r"))[0])

    def test_spec_pull_request_needs_ready_tested_copilot_and_assignee_approval(self):
        self.assertIn("draft", self.evaluate(pull(draft=True))[1])
        self.assertEqual("failure", self.evaluate(statuses=[(gate.TESTED, "pending")])[0])
        self.assertIn("Copilot", self.evaluate(statuses=TESTED)[1])
        self.assertIn("Copilot", self.evaluate(statuses=TESTED, reviews=[COPILOT[:2] + ("b" * 40,)])[1])
        self.assertIn("approve", self.evaluate(statuses=TESTED, reviews=[COPILOT, ("carol", "APPROVED", HEAD)])[1])
        self.assertIn("approve", self.evaluate(statuses=TESTED, reviews=[COPILOT, ("alice", "APPROVED", "b" * 40)])[1])
        self.assertIn("approve", self.evaluate(statuses=TESTED, reviews=[
            COPILOT, ("alice", "APPROVED", HEAD), ("alice", "CHANGES_REQUESTED", HEAD)])[1])
        self.assertEqual("success", self.evaluate(statuses=TESTED, reviews=[
            COPILOT, ("alice", "CHANGES_REQUESTED", HEAD), ("alice", "COMMENTED", HEAD), ("alice", "APPROVED", HEAD)])[0])

    def test_update_sets_the_gate_status_on_the_head(self):
        github = FakeGitHub()
        self.assertEqual("success", gate.update(github, pull(branch="feature/x"), "https://run")[0])
        self.assertEqual([("POST", f"statuses/{HEAD}", {"state": "success", "context": gate.GATE,
                                                         "description": "Not a spec pull request.",
                                                         "target_url": "https://run"})], github.posted)


if __name__ == "__main__":
    unittest.main()
