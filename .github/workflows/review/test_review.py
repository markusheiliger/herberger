import importlib.util
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("review", ROOT / "review.py")
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)
tasks = review.tasks


def thread(id_, body, resolved=False, path="src/a.cs", line=12):
    return {"id": id_, "isResolved": resolved, "path": path, "line": line, "originalLine": None,
            "comments": {"nodes": [{"body": body, "url": f"https://x/c/{id_}"}]}}


class FakeGitHub:
    repository = "o/r"

    def __init__(self, threads=(), labels=("speckit:status:implementing",), permission="write"):
        self.threads, self.labels, self.permission = list(threads), list(labels), permission
        self.comments, self.requested, self.mutations, self.dispatched, self.drafts = [], [], [], [], []

    def spec_issues(self):
        return {"x": {"number": 7, "assignees": [{"login": "alice", "type": "User"}],
                      "labels": [{"name": l} for l in self.labels]}}

    def get(self, path):
        return {"permission": self.permission}

    def comment(self, number, body):
        self.comments.append(body)

    def request_reviews(self, number, reviewers, log):
        self.requested += reviewers
        return list(reviewers)

    def graphql(self, query, variables):
        if "reviewThreads" in query:
            return {"repository": {"pullRequest": {"reviewThreads": {
                "pageInfo": {"hasNextPage": False, "endCursor": None}, "nodes": self.threads}}}}
        self.mutations.append((query.split("(")[1].split("{")[-1].strip(), variables))
        return {}

    def set_draft(self, node_id, draft):
        self.drafts.append(draft)

    def dispatch(self, workflow, ref, inputs):
        self.dispatched.append(inputs)


def event(login="copilot-pull-request-reviewer[bot]", state="commented", body="", draft=False, branch="specs/x",
          user_type="Bot"):
    return {"review": {"id": 5, "user": {"login": login, "type": user_type}, "state": state, "body": body,
                       "html_url": "https://x/pull/9#review-5"},
            "pull_request": {"number": 9, "state": "open", "draft": draft, "node_id": "PR_9",
                             "head": {"ref": branch, "repo": {"full_name": "o/r"}}}}


def human(state="changes_requested", body=""):
    return event(login="alice", state=state, body=body, user_type="User")


class ReviewTests(unittest.TestCase):
    def setUp(self):
        self.committed, self.gates = [], []
        gate = patch.object(review, "refresh_gate", side_effect=lambda github, number: self.gates.append(number))
        gate.start()
        self.addCleanup(gate.stop)

    def commit(self, branch, spec, author, descriptions):
        self.committed.append((branch, spec, author, descriptions))
        return [f"T{100 + i}" for i in range(len(descriptions))], False

    def test_copilot_review_requests_the_assignees(self):
        github = FakeGitHub()
        review.handle(github, event(), print, self.commit)
        self.assertEqual(["alice"], github.requested)
        self.assertIn("**Request changes**", github.comments[0])
        self.assertEqual(([], [9]), (self.committed, self.gates))

    def test_request_changes_turns_unresolved_threads_and_text_into_one_phase(self):
        github = FakeGitHub([thread("A", "Validate the email.\n```suggestion\nx\n```"), thread("B", "Done", True),
                             thread("C", "```suggestion\ny\n```")])
        review.handle(github, human(body="Also log rejected input."), print, self.commit)
        self.assertEqual([("specs/x", "x", "alice", [
            "Validate the email. (review comment on `src/a.cs` line 12: https://x/c/A)",
            "Also log rejected input. (review: https://x/pull/9#review-5)"])], self.committed)
        self.assertEqual([("addPullRequestReviewThreadReply", {"thread": "A", "body": "Added as T100 in `specs/x/tasks.md`."}),
                          ("resolveReviewThread", {"thread": "A"})], github.mutations)
        self.assertEqual([True], github.drafts)
        self.assertEqual([{"issue": 7, "branch": "specs/x", "reason": "T100 to T101 from review"}], github.dispatched)
        self.assertIn("Implementation continues", github.comments[0])
        self.assertEqual([9], self.gates)

    def test_request_changes_without_threads_or_text_adds_nothing(self):
        github = FakeGitHub([thread("A", "Fine", True)])
        review.handle(github, human(), print, self.commit)
        self.assertEqual(([], [], []), (self.committed, github.drafts, github.dispatched))
        self.assertIn("nothing to implement", github.comments[0])

    def test_stopped_implementation_asks_for_retry(self):
        github = FakeGitHub([thread("A", "Fix it.")], labels=["speckit:status:failed"])
        review.handle(github, human(), print, self.commit)
        self.assertEqual([], github.dispatched)
        self.assertIn("/retry", github.comments[0])

    def test_ignores_drafts_approvals_readers_and_other_branches(self):
        cases = (event(draft=True), human(state="approved"), human(state="commented"), event(branch="feature/x"))
        for item in cases:
            github = FakeGitHub([thread("A", "Fix it.")])
            review.handle(github, item, lambda message: None, self.commit)
            self.assertEqual(([], [], []), (github.requested, github.comments, self.committed))
        github = FakeGitHub([thread("A", "Fix it.")], permission="read")
        review.handle(github, human(), lambda message: None, self.commit)
        self.assertEqual(([], []), (github.comments, self.committed))

    def test_each_review_round_appends_a_new_phase(self):
        text = "## Phase 1: Review fixes\n\n- [X] T001 Old\n"
        content, ids = tasks.append(text, "Review fixes", ["New"], reuse=False)
        self.assertEqual(["T002"], ids)
        self.assertIn("## Phase 2: Review fixes\n\n- [ ] T002 New\n", content)

    def test_commit_tasks_pushes_one_phase_to_the_spec_branch(self):
        import os
        import subprocess
        import tempfile

        def git(cwd, *args):
            return subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@t", *args], cwd=cwd, check=True,
                                  capture_output=True, text=True).stdout.strip()

        with tempfile.TemporaryDirectory() as temp:
            origin, work = Path(temp) / "origin.git", Path(temp) / "work"
            git(temp, "init", "-q", "--bare", "-b", "specs/x", str(origin))
            git(temp, "clone", "-q", str(origin), str(work))
            (work / "specs" / "x").mkdir(parents=True)
            (work / "specs" / "x" / "tasks.md").write_bytes(b"## Phase 1: Setup\r\n\r\n- [X] T001 Old\r\n")
            (work / "specs" / "x" / "spec.md").write_text("**Status**: Ready\n", encoding="utf-8")
            git(work, "add", ".")
            git(work, "commit", "-qm", "base")
            git(work, "push", "-q", "origin", "HEAD:specs/x")
            cwd = os.getcwd()
            os.chdir(work)
            try:
                self.assertEqual((["T002", "T003"], False), review.commit_tasks("specs/x", "x", "alice", ["A", "B"]))
            finally:
                os.chdir(cwd)
            pushed = git(work, "show", "origin/specs/x:specs/x/tasks.md")
            self.assertTrue(pushed.endswith("## Phase 2: Review fixes\n\n- [ ] T002 A\n- [ ] T003 B"))
            message = git(work, "log", "-1", "--format=%B", "origin/specs/x")
            self.assertTrue(message.startswith("Review fixes: append T002 to T003 from @alice"))
            self.assertTrue(message.endswith("Spec: x"))


if __name__ == "__main__":
    unittest.main()
