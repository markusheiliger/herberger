import importlib.util
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("review", ROOT / "review.py")
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)
tasks = review.tasks


def thread(id_, body, resolved=False, path="src/a.cs", line=12, replies=()):
    comments = [{"body": body, "url": f"https://x/c/{id_}"}]
    comments += [{"body": text, "url": f"https://x/c/{id_}r{n}", "author": {"login": login, "__typename": kind}}
                 for n, (login, kind, text) in enumerate(replies)]
    return {"id": id_, "isResolved": resolved, "path": path, "line": line, "originalLine": None,
            "comments": {"nodes": comments}}


def item(id_, kind, item_id, resolved=False, replies=(), bot=()):
    body = f"<!-- speckit-item: {kind} {item_id} -->\n**{item_id}** text of {item_id}\n\n```\n/answer x\n```"
    path = "specs/x/learnings.md" if kind == "decision" else "specs/x/ledger.md"
    return thread(id_, body, resolved, path, 5, [("alice", "User", r) for r in replies]
                  + [("github-actions", "Bot", r) for r in bot])


class FakeGitHub:
    repository = "o/r"

    def __init__(self, threads=(), labels=("speckit:status:implementing",), permission="write"):
        self.threads, self.labels, self.permission = list(threads), list(labels), permission
        self.comments, self.requested, self.mutations, self.dispatched, self.drafts = [], [], [], [], []
        self.issues, self.removed, self.upserts = [], [], []

    def open_issue(self, title, body):
        self.issues.append((title, body))
        return 40 + len(self.issues), True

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

    def remove_label(self, number, name):
        self.removed.append(name)

    def upsert_comment(self, number, marker, body):
        self.upserts.append(marker)

    def dispatch(self, workflow, ref, inputs):
        self.dispatched.append(inputs)


def event(login="copilot-pull-request-reviewer[bot]", state="commented", body="", draft=False, branch="specs/x",
          user_type="Bot", labels=()):
    return {"review": {"id": 5, "user": {"login": login, "type": user_type}, "state": state, "body": body,
                       "html_url": "https://x/pull/9#review-5"},
            "pull_request": {"number": 9, "state": "open", "draft": draft, "node_id": "PR_9",
                             "labels": [{"name": name} for name in labels],
                             "head": {"ref": branch, "repo": {"full_name": "o/r"}}}}


def human(state="changes_requested", body="", **pull):
    return event(login="alice", state=state, body=body, user_type="User", **pull)


class ReviewTests(unittest.TestCase):
    def setUp(self):
        self.committed, self.answers = [], []

    def commit(self, branch, spec, author, descriptions, answers=()):
        if descriptions:
            self.committed.append((branch, spec, author, descriptions))
        self.answers += [(a["id"], a["command"], a["argument"], a["task"]) for a in answers]
        return [f"T{100 + i}" for i in range(len(descriptions))], False

    def test_copilot_review_requests_the_assignees(self):
        github = FakeGitHub()
        review.handle(github, event(), print, self.commit)
        self.assertEqual(["alice"], github.requested)
        self.assertIn("**Request changes**", github.comments[0])
        self.assertEqual([], self.committed)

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
        cases = (event(draft=True), human(state="commented", draft=True), human(state="approved"),
                 human(state="commented"), event(branch="feature/x"))
        for item in cases:
            github = FakeGitHub([thread("A", "Fix it.")])
            review.handle(github, item, lambda message: None, self.commit)
            self.assertEqual(([], [], []), (github.requested, github.comments, self.committed))
        github = FakeGitHub([thread("A", "Fix it.")], permission="read")
        review.handle(github, human(), lambda message: None, self.commit)
        self.assertEqual(([], []), (github.comments, self.committed))

    def replies(self, github, mutation="addPullRequestReviewThreadReply"):
        return [(v["thread"], v.get("body", "")) for q, v in github.mutations if q == mutation]

    def test_handed_over_draft_settles_items_before_the_code_review(self):
        handoff = {"draft": True, "labels": ["speckit:handoff"]}
        github = FakeGitHub([item("D1", "decision", "OD1", True, ["/answer Keep it."])])
        review.handle(github, event(**handoff), print, self.commit)
        self.assertEqual(([], [], []), (github.requested, github.comments, self.answers))
        for left in ((["OD2"], []), ([], [])):
            self.answers = []
            github = FakeGitHub([item("D1", "decision", "OD1", True, ["/answer Keep it."])])
            with patch.object(review.items, "unsettled", return_value=([(i, "t") for i in left[0]], [])), \
                    patch.object(review.items, "mark_implemented") as marked:
                review.handle(github, human(state="commented", **handoff), print, self.commit)
            self.assertEqual([("OD1", "/answer", "Keep it.", None)], self.answers)
            if left[0]:
                self.assertFalse(marked.called)
                self.assertEqual(([], [], []), (github.drafts, github.requested, github.removed))
                self.assertIn("Still to settle before the code review: OD2.", github.comments[-1])
            else:
                marked.assert_called_once_with("x", "specs/x")
                self.assertEqual(([False], ["copilot-pull-request-reviewer[bot]"], ["speckit:handoff"]),
                                 (github.drafts, github.requested, github.removed))
                self.assertEqual(["<!-- speckit-handoff: x -->"], github.upserts)
                self.assertIn("ready for review", github.comments[0])
        github = FakeGitHub([item("D1", "decision", "OD1", True, ["/task Retry three times."])])
        with patch.object(review.items, "mark_implemented") as marked:
            review.handle(github, human(state="commented", **handoff), print, self.commit)
        self.assertFalse(marked.called)
        self.assertEqual(([], [], ["speckit:handoff"]), (github.drafts, github.requested, github.removed))
        self.assertEqual("T100 to T100 from review", github.dispatched[0]["reason"])
        self.assertNotIn("draft again", github.comments[-1])

    def test_resolved_item_threads_apply_their_command_whatever_the_verdict(self):
        for state in ("approved", "commented", "changes_requested"):
            self.committed, self.answers = [], []
            github = FakeGitHub([
                item("D1", "decision", "OD1", True, ["/answer Keep it as built."]),
                item("D2", "decision", "OD2", True, ["first thought", "/task Retry three times."]),
                item("D3", "decision", "OD3", True, ["/issue Correct the contract\n## Spec input\n\nWhy."]),
                item("C1", "check", "SC-007", True, ["```\n/confirm Checked with NVDA.\n```"]),
                item("C2", "check", "SC-005", True, ["/defer Release qualification."]),
                item("C3", "check", "SC-008", True, ["/answer wrong command"]),
                item("C4", "check", "SC-009", True),
                item("C5", "check", "SC-010", False, ["/confirm Later."]),
                item("C6", "check", "SC-011", True, ["/confirm Old"], bot=["<!-- speckit-applied -->done"]),
                item("C7", "check", "SC-012"),
                thread("A", "Fix it."),
            ])
            review.handle(github, human(state=state), print, self.commit)
            tasks_ = ["OD2: Retry three times. (review comment on `specs/x/learnings.md` line 5: https://x/c/D2)"]
            if state == "changes_requested":
                tasks_.append("Fix it. (review comment on `src/a.cs` line 12: https://x/c/A)")
            self.assertEqual([("specs/x", "x", "alice", tasks_)], self.committed)
            self.assertEqual([("OD1", "/answer", "Keep it as built.", None), ("OD2", "/task", "Retry three times.", 0),
                              ("OD3", "/issue", "Correct the contract\n## Spec input\n\nWhy.", None),
                              ("SC-007", "/confirm", "Checked with NVDA.", None),
                              ("SC-005", "/defer", "Release qualification.", None)], self.answers)
            self.assertEqual([("Correct the contract", "## Spec input\n\nWhy.\n\nFollow-up of OD3 in `specs/x`: "
                               "https://x/c/D3")], github.issues)
            self.assertEqual(["C3", "C4"], [t for t, _ in self.replies(github, "unresolveReviewThread")])
            replies = dict(self.replies(github))
            self.assertIn("`/answer` does not settle a check", replies["C3"])
            self.assertIn("without a command", replies["C4"])
            self.assertIn("not applied yet", replies["C5"])
            self.assertIn("<!-- speckit-pending: https://x/c/C5r0 -->", replies["C5"])
            self.assertTrue(replies["D3"].startswith("<!-- speckit-applied -->Created #41"))
            self.assertIn("Added as T100", replies["D2"])
            self.assertIn("confirmed by reviewer", replies["C1"])
            self.assertNotIn("C6", replies)
            self.assertNotIn("C7", replies)
            self.assertEqual([True], github.drafts)

    def test_a_waiting_command_is_announced_once(self):
        github = FakeGitHub([item("C5", "check", "SC-010", False, ["/confirm Later."],
                                  bot=["<!-- speckit-pending: https://x/c/C5r0 -->waits"])])
        review.handle(github, human(state="commented"), print, self.commit)
        self.assertEqual(([], [], []), (github.mutations, github.comments, self.committed))

    def test_answers_are_recorded_under_the_decision_and_in_the_ledger_row(self):
        learnings = "## Open spec decisions\n\n### OD1: Retry\n- **Question**: How often?\n\n### OD2: Other\n- x\n"
        recorded = review.record_decision(learnings, "OD1", "Three. (@alice: u)")
        self.assertIn("- **Question**: How often?\n- **Answer**: Three. (@alice: u)\n\n### OD2", recorded)
        self.assertEqual(recorded, review.record_decision(recorded, "OD1", "Again"))
        self.assertTrue(review.record_decision(learnings, "OD2", "Y").endswith("- x\n- **Answer**: Y\n"))
        ledger = "| ID | Result | Evidence | Checked at |\n| SC-2 | needs human verification | why | abc |\n"
        self.assertIn("| SC-2 | deferred by reviewer | a / b | abc |",
                      review.record_check(ledger, "SC-2", "deferred by reviewer", "a | b"))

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
            (work / "specs" / "x" / "learnings.md").write_text("### OD1: Retry\n- q\n", encoding="utf-8")
            git(work, "add", ".")
            git(work, "commit", "-qm", "learnings")
            git(work, "push", "-q", "origin", "HEAD:specs/x")
            os.chdir(work)
            try:
                answer = {"kind": "decision", "id": "OD1", "command": "/answer", "argument": "Three", "task": None,
                          "thread": {"comments": {"nodes": [{"url": "https://x/c/D"}]}}}
                self.assertEqual(([], False), review.commit_review("specs/x", "x", "alice", [], [answer]))
            finally:
                os.chdir(cwd)
            self.assertEqual("### OD1: Retry\n- q\n- **Answer**: Three. (@alice: https://x/c/D)",
                             git(work, "show", "origin/specs/x:specs/x/learnings.md"))
            self.assertTrue(git(work, "log", "-1", "--format=%s", "origin/specs/x")
                            .startswith("Review answers: record 1 from @alice"))


if __name__ == "__main__":
    unittest.main()
