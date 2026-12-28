import importlib.util
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, ROOT / path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


sync = load("sync", "sync.py")
github = sys.modules["github"]

PLATFORM = "20261221-210832-platform"
LAYOUT = "20261221-190308-layout"
OLD = "20261216-221706-old"


class FakeGitHub(sync.GitHub):
    def __init__(self, issues, blocked_by=None, commits=None, others=None):
        super().__init__("token", "o/r")
        self.issues, self.blocked_by, self.commits, self.calls = issues, blocked_by or {}, commits or {}, []
        self.others = others or {}

    def get(self, path, accept_missing=False):
        return self.others.get(int(path.split("/")[1]))

    def graphql(self, query, variables):
        self.calls.append(("GRAPHQL", query, variables))
        return {}

    def paginate(self, path, key=None):
        if path.startswith("labels"):
            return [{"name": name} for name in github.LABELS]
        if path.startswith("issues?"):
            return self.issues
        if path.startswith("commits?"):
            spec_path = path.split("path=")[1].split("&")[0]
            return [{"author": author} for author in self.commits.get(spec_path, [])]
        number = int(path.split("/")[1])
        return [{"id": i} for i in self.blocked_by.get(number, [])]

    def request(self, method, path, data=None):
        self.calls.append((method, path, data))
        return {}, None


def graph_spec(spec_id, status="Draft", dependencies=(), superseded_by=(), tasks=None, checks=(),
               workflow_tasks=(), source_issues=()):
    return {"workflow_tasks": list(workflow_tasks), "id": spec_id, "path": f"specs/{spec_id}", "title": spec_id, "status": status,
            "dependencies": [{"id": d, "reason": "needed"} for d in dependencies], "supersedes": [],
            "superseded_by": list(superseded_by), "tasks": tasks, "checks": list(checks), "errors": [],
            "source_issues": list(source_issues)}


def issue(number, spec_id, labels, state="open", assignees=()):
    return {"number": number, "id": number * 100, "node_id": f"I_{number}", "title": spec_id, "state": state,
            "body": f"<!-- speckit-spec: {spec_id} -->", "labels": [{"name": l} for l in labels],
            "assignees": [{"login": a} for a in assignees]}


class SyncTests(unittest.TestCase):
    context = {"server": "https://github.com", "repository": "o/r", "ref": "main", "sha": "abcdef0"}

    def run_sync(self, graph_specs, issues, blocked_by=None, commits=None, others=None):
        fake = FakeGitHub(issues, blocked_by, commits, others)
        sync.sync(fake, {"specs": {s["id"]: s for s in graph_specs}}, self.context, lambda _: None)
        return fake.calls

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

    def test_keeps_workflow_statuses_and_closes_implemented_without_implement_labels(self):
        calls = self.run_sync(
            [graph_spec(LAYOUT, status="Ready"), graph_spec(OLD, status="Ready"),
             graph_spec(PLATFORM, status="Implemented", tasks={"done": 3, "open": 0})],
            [issue(1, LAYOUT, ["speckit:spec", "speckit:status:implementing", "bug"]),
             issue(3, OLD, ["speckit:spec", "speckit:status:failed"]),
             issue(2, PLATFORM, ["speckit:spec", "speckit:status:implementing", "speckit:implement:github"])])
        self.assertNotIn("labels", self.patch(calls, 1))
        self.assertNotIn("labels", self.patch(calls, 3))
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

    def test_assigns_human_committers_without_removing_assignees(self):
        calls = self.run_sync(
            [graph_spec(LAYOUT)], [issue(1, LAYOUT, ["speckit:spec"], assignees=["alice"])],
            commits={f"specs/{LAYOUT}": [{"login": "alice", "type": "User"}, {"login": "bob", "type": "User"},
                                         {"login": "github-actions[bot]", "type": "Bot"}, None]})
        self.assertIn(("POST", "issues/1/assignees", {"assignees": ["bob"]}), calls)
        self.assertFalse(any(m == "DELETE" and "assignees" in p for m, p, _ in calls))

    def test_closes_open_source_issues_as_duplicates_of_the_spec_issue(self):
        calls = self.run_sync(
            [graph_spec(LAYOUT), graph_spec(PLATFORM, source_issues=[9, 12, 13, 14, 15, 1])],
            [issue(1, LAYOUT, ["speckit:spec"]), issue(2, PLATFORM, ["speckit:spec"])],
            others={9: {"number": 9, "node_id": "I_9", "state": "open"},
                    12: {"number": 12, "node_id": "I_12", "state": "open"},
                    13: {"number": 13, "node_id": "I_13", "state": "closed"},
                    15: {"number": 15, "node_id": "PR_15", "state": "open", "pull_request": {}}})
        closed = [v for m, _, v in calls if m == "GRAPHQL"]
        self.assertEqual([{"id": "I_9", "duplicate": "I_2"}, {"id": "I_12", "duplicate": "I_2"}], closed)
        body = self.patch(calls, 2)["body"]
        self.assertIn("### Replaces\n\n- #9\n- #12\n- #13\n", body)
        self.assertIn("- #14: not found", body)
        self.assertIn("- #15: is a pull request", body)
        self.assertIn("- #1: is a spec issue", body)
        self.assertNotIn("### Replaces", self.patch(calls, 1)["body"])

    def test_removes_github_implementation_when_tasks_change_workflows(self):
        calls = self.run_sync([graph_spec(LAYOUT, status="Ready", workflow_tasks=["T004"])],
                              [issue(1, LAYOUT, ["speckit:spec", "speckit:implement:github"])])
        self.assertNotIn("speckit:implement:github", self.patch(calls, 1)["labels"])
        self.assertIn("locally only", self.patch(calls, 1)["body"])
        self.assertTrue(any(m == "POST" and p == "issues/1/comments" for m, p, _ in calls))


if __name__ == "__main__":
    unittest.main()
