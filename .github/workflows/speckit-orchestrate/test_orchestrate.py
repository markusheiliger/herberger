import importlib.util
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("orchestrate", ROOT / "orchestrate.py")
orchestrate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(orchestrate)
github = sys.modules["github"]


def issue(number, labels, spec_id=None):
    return {"number": number, "state": "open", "title": f"Spec {number}", "assignees": [{"login": "alice"}],
            "body": f"<!-- speckit-spec: {spec_id or f'2026-{number}'} -->", "labels": [{"name": l} for l in labels]}


READY = ["speckit:spec", "speckit:status:ready", "speckit:implement:github"]


class FakeGitHub(github.GitHub):
    def __init__(self, fail_on=None):
        super().__init__("token", "o/r")
        self.calls, self.fail_on, self.history = [], fail_on, {}

    def request(self, method, path, data=None, accept_missing=False):
        self.calls.append((method, path, data))
        if self.fail_on and self.fail_on in path:
            raise RuntimeError("boom")
        if path.startswith("git/ref/heads/specs/"):
            return None, None
        if path.startswith("git/ref/heads/"):
            return {"object": {"sha": "base"}}, None
        if path.startswith("git/commits/"):
            return {"tree": {"sha": "tree"}}, None
        if path == "git/commits":
            return {"sha": "empty"}, None
        if path.startswith("pulls?") and "state=all" in path:
            return self.history.get(path.split("specs/")[1].split("&")[0], []), None
        if path.startswith("pulls?"):
            return [], None
        if path == "pulls":
            return {"number": 42}, None
        return {}, None


class OrchestrateTests(unittest.TestCase):
    def test_plan_counts_in_flight_and_orders_candidates(self):
        issues = [issue(9, READY), issue(3, READY), issue(4, ["speckit:spec", "speckit:status:implementing"]),
                  issue(5, READY + ["speckit:implement:local"]), issue(6, ["speckit:spec", "speckit:status:draft",
                                                                           "speckit:implement:github"])]
        slots, candidates = orchestrate.plan(issues, 2)
        self.assertEqual((1, [3, 9]), (slots, [c["number"] for c in candidates]))

    def test_start_swaps_label_creates_branch_and_draft_pr_and_dispatches(self):
        fake = FakeGitHub()
        self.assertTrue(orchestrate.start(fake, issue(3, READY, "20261222-x"), "main", lambda _: None))
        self.assertEqual(("PUT", "issues/3/labels", {"labels": ["speckit:implement:github", "speckit:spec",
                                                                 "speckit:status:implementing"]}), fake.calls[0])
        self.assertIn(("POST", "git/refs", {"ref": "refs/heads/specs/20261222-x", "sha": "empty"}), fake.calls)
        pull = next(d for m, p, d in fake.calls if (m, p) == ("POST", "pulls"))
        self.assertEqual((True, "specs/20261222-x"), (pull["draft"], pull["head"]))
        self.assertIn(("POST", "issues/42/assignees", {"assignees": ["alice"]}), fake.calls)
        self.assertIn(("POST", "actions/workflows/speckit-implement.yml/dispatches",
                       {"ref": "main", "inputs": {"issue": "3", "branch": "specs/20261222-x"}}), fake.calls)

    def test_start_restores_ready_when_a_step_fails(self):
        fake = FakeGitHub(fail_on="dispatches")
        self.assertFalse(orchestrate.start(fake, issue(3, READY), "main", lambda _: None))
        restore = [d for m, p, d in fake.calls if (m, p) == ("PUT", "issues/3/labels")][-1]
        self.assertIn("speckit:status:ready", restore["labels"])

    def test_releases_implementing_issues_whose_pull_request_closed_unmerged(self):
        fake = FakeGitHub()
        fake.history = {"a": [{"number": 8, "state": "closed", "merged_at": None}],
                        "b": [{"number": 9, "state": "closed", "merged_at": "2026-12-22T10:00:00Z"}],
                        "c": [{"number": 10, "state": "open"}]}
        implementing = ["speckit:spec", "speckit:status:implementing", "speckit:implement:github"]
        issues = [issue(1, implementing, "a"), issue(2, implementing, "b"), issue(3, implementing, "c")]
        orchestrate.release_abandoned(fake, issues, lambda _: None)
        puts = [(p, d) for m, p, d in fake.calls if m == "PUT"]
        self.assertEqual([("issues/1/labels", {"labels": ["speckit:spec", "speckit:status:ready"]})], puts)
        self.assertEqual(1, orchestrate.plan(issues, 3)[0])


if __name__ == "__main__":
    unittest.main()
