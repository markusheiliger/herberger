import importlib.util
import os
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent


def load(name, path):
    module_spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(module_spec)
    module_spec.loader.exec_module(module)
    return module


spec = importlib.util.spec_from_file_location("implement", ROOT / "implement.py")
implement = importlib.util.module_from_spec(spec)
spec.loader.exec_module(implement)
tasks = sys.modules["tasks"]

TASKS = "# Tasks\r\n\r\n## Phase 1: Setup\r\n\r\n- [X] T001 Create it\r\n- [ ] T002 Test it\r\n"


class DecideTests(unittest.TestCase):
    def test_tasks_first_then_converge_until_converged(self):
        self.assertEqual(("task", "T002"), implement.decide_action(["T002", "T003"], True))
        for _ in range(10):
            self.assertEqual(("converge", "converge"), implement.decide_action([], False))
        self.assertEqual(("test", "build"), implement.decide_action([], True))
        self.assertEqual(("review", "review"), implement.decide_action([], True, True))
        self.assertEqual(("converge", "converge"), implement.decide_action([], False, True))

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
                  "CONVERGED": "false", "FIX_ROUND": "0"}
        with patch.dict(os.environ, values, clear=True), patch.object(implement, "tasks_text", return_value=""):
            run = implement.Run(fake)
            run.next()
        workflow, ref, inputs = fake.dispatch_args
        self.assertEqual(("implement.yml", "main"), (workflow, ref))
        self.assertEqual("specs/example", inputs["branch"])

        text = "## Phase 1: Setup\n\n- [X] T001 Create it\n\n## Phase 2: Story (Priority: P1)\n\n- [ ] T002 Build it\n"
        with patch.dict(os.environ, values, clear=True), patch.object(implement, "tasks_text", return_value=text):
            implement.Run(fake).next()
        self.assertEqual("Phase 2: Story", fake.dispatch_args[2]["reason"])
        with patch.dict(os.environ, values, clear=True), patch.object(implement, "tasks_text", return_value=text):
            implement.Run(fake).next(reason="proof run", proof_round=1)
        self.assertEqual("Phase 2: Story", fake.dispatch_args[2]["reason"])
        done = text.replace("- [ ] T002", "- [X] T002")
        with patch.dict(os.environ, values, clear=True), patch.object(implement, "tasks_text", return_value=done):
            implement.Run(fake).next(reason="proof run", converged="true", proof_round=1)
        self.assertEqual("proof run", fake.dispatch_args[2]["reason"])

    def test_retry_note_is_carried_until_a_task_phase_is_done(self):
        class FakeGitHub:
            repository = "o/r"

            def dispatch(self, workflow, ref, inputs):
                self.inputs = inputs

        fake = FakeGitHub()
        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "NOTE": "T480: quarantine"}
        with patch.dict(os.environ, {**values, "ACTION": "merge"}, clear=True), \
                patch.object(implement, "tasks_text", return_value=""):
            implement.Run(fake).next()
        self.assertEqual("T480: quarantine", fake.inputs["note"])
        with patch.dict(os.environ, {**values, "ACTION": "task"}, clear=True), \
                patch.object(implement, "tasks_text", return_value=""):
            implement.Run(fake).next()
        self.assertEqual("", fake.inputs["note"])

    def test_stop_comment_recommends_one_retry(self):
        url, branch = "https://run", "specs/x"
        plain = implement.stop_comment("No token.", url, branch)
        self.assertIn("**Recommended:** Fix the cause yourself on `specs/x`", plain)
        self.assertIn("```\n/retry\n```", plain)
        self.assertIn("`/retry <your decision>`", plain)
        noted = implement.stop_comment("T480 could not be reproduced.", url, branch,
                                       "T480: quarantine the test, tracked in #<issue>")
        self.assertIn("```\n/retry T480: quarantine the test, tracked in #<issue>\n```", noted)
        self.assertIn("Replace each `<...>` placeholder", noted)
        self.assertLess(noted.index("/retry T480"), noted.index("<details>"))
        self.assertIn("plain `/retry`", noted[noted.index("<details>"):])
        self.assertNotIn("placeholder", implement.stop_comment("x", url, branch, "T480: quarantine it"))

    def test_stop_comment_recommends_issue_with_its_content_then_retry(self):
        retry = "T480: quarantine the test, tracked in #<issue>"
        body = "## Spec input\n\n```bash\nnpm test\n```\n/retry is not a command here\n  /issue nor this"
        issue = {"title": "Flaky tests", "body": body}
        text = implement.stop_comment("Stopped.", "https://run", "specs/x", retry, issue)
        block = re.search(r"^(`{4,})\n(.*?)\n\1$", text, re.MULTILINE | re.DOTALL).group(2)
        commands = load("commands_parser", ROOT.parent / "commands" / "commands.py")
        (_, issue_text), (_, retry_text) = commands.parse(block)
        self.assertEqual(issue_text.split("\n", 1)[0], "Flaky tests")
        self.assertIn("```bash\nnpm test\n```\n\\/retry is not a command here\n  \\/issue nor this", issue_text)
        self.assertEqual(retry, retry_text)
        self.assertIn("nor this\n\n/retry T480", block)
        plain = implement.stop_comment("Stopped.", "https://run", "specs/x", "T480: quarantine it", issue)
        self.assertNotIn("/issue", plain)
    def test_a_stop_warns_and_links_its_comment_in_the_summary(self):
        class FakeGitHub:
            repository = "o/r"

            def get(self, path):
                return {"labels": []}

            def set_labels(self, number, labels):
                pass

            def comment(self, number, body):
                return f"https://github.com/o/r/pull/{number}#issuecomment-1"

        values = {"ISSUE": "4", "BRANCH": "specs/example", "PULL_REQUEST": "8"}
        with patch.dict(os.environ, values, clear=True), patch("builtins.print") as printed:
            run = implement.Run(FakeGitHub())
            run.fail("T480 could not be reproduced.\n\nMore.")
        warning = next(c.args[0] for c in printed.call_args_list if c.args[0].startswith("::warning"))
        self.assertEqual("::warning title=Implementation stopped::T480 could not be reproduced. "
                         "Next steps: https://github.com/o/r/pull/8#issuecomment-1", warning)
        self.assertEqual("**Implementation stopped.** [What to do next](https://github.com/o/r/pull/8#issuecomment-1)",
                         run.lines[0])

    def test_open_or_just_implemented_tasks_are_not_converged(self):
        class FakeGitHub:
            repository = "o/r"

            def dispatch(self, workflow, ref, inputs):
                self.inputs = inputs

        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "CONVERGED": "true"}
        open_text, done = "## Phase 1: Fixes\n\n- [ ] T001 Fix it\n", "## Phase 1: Fixes\n\n- [X] T001 Fix it\n"
        for action, text, converged, reason in (("test", open_text, "false", "Phase 1: Fixes"),
                                                ("task", done, "false", "converge"),
                                                ("test", done, "true", "build")):
            fake = FakeGitHub()
            with patch.dict(os.environ, {**values, "ACTION": action}, clear=True), \
                    patch.object(implement, "tasks_text", return_value=text):
                implement.Run(fake).next()
            self.assertEqual((converged, reason), (fake.inputs["converged"], fake.inputs["reason"]))

    def test_test_branch_completes_analyzes_or_proves(self):
        after = implement.after_test
        self.assertEqual("complete", after("success", "skipped", "", "", 0, 0)[0])
        self.assertEqual(("next", {"fix_round": 1, "proof_round": 0}, ""),
                         after("failure", "success", "committed", "abc", 0, 1))
        self.assertEqual(("next", {"proof_round": 1}, "proof run"), after("failure", "success", "environment", "", 0, 0))
        self.assertIn("environment reasons", after("failure", "success", "environment", "", 0,
                                                   implement.MAX_PROOF_ROUNDS)[2])
        self.assertIn("rounds of fix tasks", after("failure", "skipped", "", "", implement.MAX_FIX_ROUNDS, 0)[2])
        self.assertIn("did not finish", after("failure", "failure", "", "", 0, 0)[2])
        self.assertIn("could not tell", after("failure", "success", "noop", "", 0, 0)[2])
        self.assertIn("> Log shows nothing useful.",
                      after("failure", "success", "noop", "", 0, 0, "Log shows nothing useful.")[2])
        with patch.dict(os.environ, {"AGENT_REASON": '"T184 needs a person."'}, clear=True):
            self.assertEqual("T184 needs a person.", implement.agent_reason("AGENT_REASON"))
        with patch.dict(os.environ, {"AGENT_REASON": "not json"}, clear=True):
            self.assertEqual("", implement.agent_reason("AGENT_REASON"))
        self.assertEqual("fail", after("cancelled", "skipped", "", "", 0, 0)[0])

    def test_committed_and_pushed_work_counts_even_when_a_later_step_failed(self):
        finished = implement.agent_finished
        self.assertTrue(finished("success", "noop", ""))
        self.assertTrue(finished("failure", "committed", "abc"))
        self.assertFalse(finished("failure", "committed", ""))
        self.assertFalse(finished("failure", "environment", "abc"))
        self.assertEqual(("next", {"fix_round": 1, "proof_round": 0}, ""),
                         implement.after_test("failure", "failure", "committed", "abc", 0, 0))

    def test_passed_test_reviews_only_at_the_tested_commit(self):
        class FakeGitHub:
            repository = "o/r"

            def __init__(self):
                self.dispatched = []

            def dispatch(self, workflow, ref, inputs):
                self.dispatched.append(inputs)

        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                  "CONVERGED": "true", "ACTION": "test", "TEST_RESULT": "success", "TESTED_SHA": "a" * 40}
        done = "## Phase 1: Setup\n\n- [X] T001 Create it\n"
        for head, reason, tested in (("a" * 40, "review", "a" * 40), ("b" * 40, "retest", "")):
            fake = FakeGitHub()
            with patch.dict(os.environ, values, clear=True), \
                    patch.object(implement, "from_env", return_value=fake), \
                    patch.object(implement, "tasks_text", return_value=done), \
                    patch.object(implement, "git", return_value=subprocess.CompletedProcess([], 0, head + "\n")):
                implement.finish()
            self.assertEqual([(reason, tested)], [(i["reason"], i["tested"]) for i in fake.dispatched])
        with patch.object(implement, "git", return_value=subprocess.CompletedProcess([], 0, "a" * 40)):
            self.assertFalse(implement.tested_head(""))

    def test_converge_round_without_new_tasks_is_converged_even_when_it_committed(self):
        class FakeGitHub:
            repository = "o/r"

            def dispatch(self, workflow, ref, inputs):
                self.inputs = inputs

        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                  "CONVERGED": "false", "ACTION": "converge", "AGENT_RESULT": "success",
                  "AGENT_OUTCOME": "committed", "PUSHED": "abc"}
        done, appended = "## Phase 1: Setup\n\n- [X] T001 A\n", "## Phase 2: Convergence\n\n- [ ] T002 B\n"
        for text, expected in ((done, ("true", "build")), (done + appended, ("false", "Phase 2: Convergence"))):
            fake = FakeGitHub()
            with patch.dict(os.environ, values, clear=True), \
                    patch.object(implement, "from_env", return_value=fake), \
                    patch.object(implement, "tasks_text", return_value=text):
                implement.finish()
            self.assertEqual(expected, (fake.inputs["converged"], fake.inputs["reason"]))

    def test_handoff_lists_unanswered_decisions_and_human_checks(self):
        learnings = ("# Learnings\n\n## Settled themes\n\n### OD9: not a decision\n\n## Open spec decisions\n\n"
                     "<!-- ### OD0: Template example -->\n\n### OD1: Retry limit\n\n- **Answer**: three in total.\n\n"
                     "### OD2: Sign-out policy\n\n- **Question**: …\n- **Recommended**: `/issue Name the sign-out "
                     "exception`\n\n### OD3: Paging\n\n- **Question**: Which size?\n\n## Round log\n")
        ledger = ("| ID | Result | Evidence | Checked at |\n|---|---|---|---|\n"
                  "| FR-001 | met | src/a.cs | abc |\n| SC-005 | needs human verification | club network latency | abc |\n"
                  "| SC-006 | needs human verification | needs a release qualification run | abc |\n"
                  "| SC-007 | needs human verification | a screen reader | abc |\n\n## Human verification\n\n"
                  "- **SC-005**: `/confirm Quickstart §8 latency on the club network: <result>`\n")
        with tempfile.TemporaryDirectory() as folder, patch.dict(os.environ, {}, clear=True):
            spec_dir = Path(folder) / "specs" / "s"
            spec_dir.mkdir(parents=True)
            cwd = os.getcwd()
            os.chdir(folder)
            try:
                self.assertEqual("", implement.handoff_comment("o/r", "specs/s", "s"))
                (spec_dir / "learnings.md").write_text(learnings, encoding="utf-8")
                (spec_dir / "ledger.md").write_text(ledger, encoding="utf-8")
                comment = implement.handoff_comment("o/r", "specs/s", "s")
                framed = implement.handoff_comment("o/r", "specs/s", "s", 5, ["alice", "bob"])
                threads = implement.item_threads("s")
                posted, fake = [], type("G", (), {
                    "paginate": lambda self, path: [{"id": 3, "body": "<!-- speckit-item: check SC-005 -->\nold"},
                                                    {"id": 4, "body": threads[3]["body"]}],
                    "request": lambda self, method, path, data: posted.append((method, path, data))})()
                self.assertEqual(5, implement.post_item_review(fake, 9, "s", lambda message: None))
            finally:
                os.chdir(cwd)
        self.assertEqual([("specs/s/learnings.md", 15), ("specs/s/learnings.md", 20), ("specs/s/ledger.md", 4),
                          ("specs/s/ledger.md", 5), ("specs/s/ledger.md", 6)],
                         [(t["path"], t["line"]) for t in threads])
        self.assertTrue(threads[0]["body"].startswith(
            "<!-- speckit-item: decision OD2 -->\n**OD2: Sign-out policy**\n\n- **Question**: …\n\n**Recommended:**"))
        self.assertNotIn("- **Recommended**", threads[0]["body"])
        recommended = [re.search(r"```\n(.*?)\n```", t["body"], re.DOTALL).group(1) for t in threads]
        self.assertEqual(["/issue Name the sign-out exception\n## Spec input\n\n<what the follow-up spec must state "
                          "instead, and why>", "/answer <your answer>",
                          "/confirm Quickstart §8 latency on the club network: <result>",
                          "/defer <why and when it is checked>", "/confirm <what you checked, how and the result>"],
                         recommended)
        self.assertIn("`/task <the code or test change>`", threads[0]["body"])
        self.assertNotIn("`/issue <title", threads[0]["body"])
        self.assertEqual([("PATCH", "pulls/comments/3", {"body": threads[2]["body"]})], posted[:1])
        self.assertEqual([threads[0], threads[1], threads[4]], posted[1][2]["comments"])
        self.assertIn("- OD2: Sign-out policy", comment)
        self.assertNotIn("OD1", comment)
        self.assertNotIn("OD0", comment)
        self.assertNotIn("OD9", comment)
        self.assertIn("- SC-005: club network latency", comment)
        self.assertNotIn("FR-001", comment)
        self.assertTrue(comment.startswith("### Before merging"))
        self.assertTrue(framed.startswith("### Decisions before code review\n\n@alice @bob: implementation is done"))
        self.assertIn("You are not reviewing code yet", framed)
        self.assertIn("then submit a **Comment** review", framed)

    def test_review_step_marks_ready_at_the_tested_commit_and_finish_reports_it(self):
        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                  "PULL_REQUEST": "9", "TESTED_SHA": "a" * 40}
        for head, code in (("a" * 40, 0), ("b" * 40, 1)):
            with patch.dict(os.environ, values, clear=True), \
                    patch.object(implement, "from_env", return_value=type("G", (), {"repository": "o/r"})()), \
                    patch.object(implement, "git", return_value=subprocess.CompletedProcess([], 0, head)), \
                    patch.object(implement.Run, "complete") as complete:
                self.assertEqual(code, implement.review())
            self.assertEqual(code == 0, complete.called)
        for result, failed in (("success", False), ("failure", True)):
            with patch.dict(os.environ, {**values, "ACTION": "review", "REVIEW_RESULT": result}, clear=True), \
                    patch.object(implement, "from_env", return_value=type("G", (), {"repository": "o/r"})()), \
                    patch.object(implement.Run, "fail") as fail:
                implement.finish()
            self.assertEqual(failed, fail.called)

    def test_review_step_waits_for_items_before_the_code_review(self):
        class FakeGitHub:
            repository = "o/r"

            def __init__(self):
                self.labels, self.comments, self.drafts, self.requested, self.upserts = [], [], [], [], []

            def add_label(self, number, name):
                self.labels.append(("add", number, name))

            def remove_label(self, number, name):
                self.labels.append(("remove", number, name))

            def comment(self, number, body):
                self.comments.append((number, body))

            def upsert_comment(self, number, marker, body):
                self.upserts.append((number, marker))

            def get(self, path):
                return {"number": 9, "node_id": "PR_9", "draft": True}

            def set_draft(self, node_id, draft):
                self.drafts.append(draft)

            def request_reviews(self, number, reviewers, log):
                self.requested += reviewers
                return reviewers

        values = {"ISSUE": "7", "BRANCH": "specs/s", "PULL_REQUEST": "9"}
        for threads in (2, 0):
            fake = FakeGitHub()
            with patch.dict(os.environ, values, clear=True), \
                    patch.object(implement, "post_item_review", return_value=threads), \
                    patch.object(implement, "handoff_comment", return_value="list" if threads else ""), \
                    patch.object(implement.items, "mark_implemented") as marked:
                implement.Run(fake).complete()
            if threads:
                self.assertEqual([("add", 9, "speckit:handoff")], fake.labels)
                self.assertEqual(([], [], False), (fake.drafts, fake.requested, marked.called))
                self.assertEqual([(9, "<!-- speckit-handoff: s -->")], fake.upserts)
                self.assertIn("Before the code review starts, settle the 2", fake.comments[0][1])
            else:
                marked.assert_called_once_with("s", "specs/s")
                self.assertEqual(([False], [implement.COPILOT_REVIEWER]), (fake.drafts, fake.requested))
                self.assertEqual([("remove", 9, "speckit:handoff")], fake.labels)
                self.assertIn("ready for review", fake.comments[0][1])

    def test_decide_reviews_only_while_the_branch_is_at_the_tested_commit(self):
        class FakeGitHub:
            repository = "o/r"

            def get(self, path):
                return {"body": "<!-- speckit-spec: example -->", "labels": [{"name": implement.IMPLEMENTING}]}

            def latest_pull(self, branch):
                return {"number": 9, "state": "open", "draft": True}

        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                  "CONVERGED": "true"}
        for tested, action in (("a" * 40, "review"), ("b" * 40, "test"), ("", "test")):
            with patch.dict(os.environ, {**values, "TESTED": tested}, clear=True), \
                    patch.object(implement, "from_env", return_value=FakeGitHub()), \
                    patch.object(implement, "sync_default_branch", return_value=("current", "")), \
                    patch.object(implement, "git", return_value=subprocess.CompletedProcess([], 0, "a" * 40)), \
                    patch.object(implement, "tasks_text", return_value=""), \
                    patch.object(implement, "output") as output:
                implement.decide()
            self.assertEqual((action, "a" * 40), (output.call_args.kwargs["action"], output.call_args.kwargs["sha"]))

    def test_decide_skips_a_spec_whose_pull_request_was_closed_without_merging(self):
        class FakeGitHub:
            repository = "o/r"

            def __init__(self, pull):
                self.pull = pull

            def get(self, path):
                return {"body": "<!-- speckit-spec: example -->", "labels": [{"name": implement.IMPLEMENTING}]}

            def latest_pull(self, branch):
                return self.pull

        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                  "BRANCH_CHECKOUT": "failure"}
        cases = (({"number": 9, "state": "closed", "merged_at": None}, "skip", "closed without merging"),
                 ({"number": 9, "state": "open", "draft": False}, "skip", "only works on draft"),
                 ({"number": 9, "state": "open", "draft": True}, "stop", "could not be checked out"),
                 (None, "stop", "No open pull request"))
        for pull, action, reason in cases:
            with patch.dict(os.environ, values, clear=True), \
                    patch.object(implement, "from_env", return_value=FakeGitHub(pull)), \
                    patch.object(implement, "tasks_text", return_value=""), \
                    patch.object(implement, "output") as output:
                implement.decide()
            values_out = output.call_args.kwargs
            self.assertEqual(action, values_out["action"])
            self.assertIn(reason, values_out["reason"])


class SyncTests(unittest.TestCase):
    """sync_default_branch against a real origin with `main` and `specs/example`."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        root = Path(self.temp.name)
        self.origin, self.main, self.spec = root / "origin.git", root / "main", root / "spec"
        self.git(root, "init", "-q", "--bare", "-b", "main", str(self.origin))
        self.git(root, "clone", "-q", str(self.origin), str(self.main))
        self.git(self.main, "symbolic-ref", "HEAD", "refs/heads/main")
        self.commit(self.main, "a.md", "base\n", "base")
        self.git(self.main, "push", "-q", "origin", "HEAD:main", "HEAD:specs/example")
        self.git(root, "clone", "-q", "-b", "specs/example", str(self.origin), str(self.spec))
        self.cwd = os.getcwd()
        os.chdir(self.spec)

    def tearDown(self):
        os.chdir(self.cwd)
        self.temp.cleanup()

    @staticmethod
    def git(cwd, *args):
        return subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@t", *args], cwd=cwd, check=True,
                              capture_output=True, text=True).stdout.strip()

    def commit(self, repo, name, text, message):
        path = Path(repo) / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
        self.git(repo, "add", name)
        self.git(repo, "commit", "-qm", message)
        if repo == self.main and self.git(repo, "branch", "--show-current") == "main":
            self.git(repo, "push", "-q", "origin", "main")

    def sync(self):
        return implement.sync_default_branch("specs/example", "example", "main")

    def test_current_when_the_spec_branch_contains_main(self):
        self.assertEqual(("current", ""), self.sync())

    def test_pushes_a_clean_merge_with_the_spec_trailer(self):
        self.commit(self.main, "b.md", "main\n", "main")
        self.commit(self.spec, "c.md", "spec\n", "spec")
        self.assertEqual(("merged", ""), self.sync())
        pushed = self.git(self.main, "ls-remote", "origin", "specs/example").split()[0]
        self.assertEqual(self.git(self.spec, "rev-parse", "HEAD"), pushed)
        self.assertIn("Spec: example", self.git(self.spec, "log", "-1", "--format=%B"))

    def test_conflicts_go_to_the_agent_and_leave_the_branch_untouched(self):
        self.commit(self.main, "a.md", "main\n", "main")
        self.commit(self.spec, "a.md", "spec\n", "spec")
        head = self.git(self.spec, "rev-parse", "HEAD")
        self.assertEqual(("conflict", ["a.md"]), self.sync())
        self.assertEqual(head, self.git(self.spec, "rev-parse", "HEAD"))
        self.assertEqual("", self.git(self.spec, "status", "--porcelain"))

    def test_workflow_changes_on_main_need_a_manual_merge(self):
        self.commit(self.main, ".github/workflows/x.yml", "on: push\n", "workflow")
        head = self.git(self.spec, "rev-parse", "HEAD")
        state, detail = self.sync()
        self.assertEqual("blocked", state)
        self.assertIn("`.github/workflows/x.yml`", detail)
        self.assertIn("git merge origin/main", detail)
        self.assertIn("SPECKIT_APP_ID", detail)
        self.assertEqual(head, self.git(self.spec, "rev-parse", "HEAD"))
        _, detail = implement.sync_default_branch("specs/example", "example", "main", app_token_failed=True)
        self.assertIn("could not be created", detail)

    def test_app_token_merges_workflow_changes(self):
        self.commit(self.main, ".github/workflows/x.yml", "on: push\n", "workflow")
        self.assertEqual(("merged", ""), implement.sync_default_branch("specs/example", "example", "main", True))
        self.assertTrue((self.spec / ".github/workflows/x.yml").exists())


class TasksTests(unittest.TestCase):
    def test_appends_a_new_phase_once_and_keeps_line_endings(self):
        text, ids = tasks.append(TASKS, "Test fixes", ["Fix `platform`"])
        text, more = tasks.append(text, "Test fixes", ["Fix `client`"])
        self.assertEqual((["T003"], ["T004"]), (ids, more))
        self.assertEqual(1, text.count("## Phase 2: Test fixes"))
        self.assertTrue(text.endswith("- [ ] T003 Fix `platform`\r\n- [ ] T004 Fix `client`\r\n"))
        self.assertEqual(["T002", "T003", "T004"], tasks.open_tasks(text))

    def test_phases_end_at_the_next_heading_and_the_current_one_has_open_tasks(self):
        text = TASKS + "\r\n## Phase 2: Story\r\n\r\n- [ ] T003 [P] Build it\r\n\r\n## Dependencies\r\n\r\n- [ ] T999 Not a task\r\n"
        self.assertEqual([(1, "Phase 1: Setup", [("T001", True, "Create it"), ("T002", False, "Test it")]),
                          (2, "Phase 2: Story", [("T003", False, "[P] Build it")])], tasks.phases(text))
        self.assertEqual(1, tasks.current_phase(text)[0])
        self.assertIsNone(tasks.current_phase(TASKS.replace("[ ] T002", "[X] T002")))


class PhaseCommentTests(unittest.TestCase):
    PHASE = (3, "Phase 3: User Story 1", [("T040", True, "Write the test"), ("T041", False, "Build " + "x" * 200)])

    def test_run_title_names_the_phase_not_a_task(self):
        self.assertEqual("Phase 3: User Story 1 - Operator Brings a Club Stamp Online Safely", implement.run_title(
            "Phase 3: User Story 1 - Operator Brings a Club Stamp Online Safely (Priority: P1) \U0001F3AF MVP"))
        self.assertEqual("Phase 10: Polish & Cross-Cutting Concerns",
                         implement.run_title("Phase 10: Polish & Cross-Cutting Concerns"))

    def test_title_links_to_the_phase_heading_in_tasks_md(self):
        title = "Phase 3: User Story 1 - Operator Brings a Club Stamp Online Safely (Priority: P1) \U0001F3AF MVP"
        with patch.dict(os.environ, {"GITHUB_SERVER_URL": "https://github.com"}, clear=True):
            url = implement.tasks_url("o/r", "specs/example", "example", title)
        self.assertEqual("https://github.com/o/r/blob/specs/example/specs/example/tasks.md"
                         "#phase-3-user-story-1---operator-brings-a-club-stamp-online-safely-priority-p1--mvp", url)
        self.assertTrue(implement.phase_comment(self.PHASE, "running", "https://run", "", url)
                        .startswith(f"### \U0001F504 [Phase 3: User Story 1]({url})\n"))

    def test_running_done_and_stopped_comments(self):
        running = implement.phase_comment(self.PHASE, "running", "https://run")
        self.assertTrue(running.startswith("### \U0001F504 Phase 3: User Story 1\n"))
        self.assertIn("Implementing 2 tasks (T040\u2013T041), one commit per task underneath. [Run](https://run)", running)
        self.assertIn("- [x] T040 Write the test", running)
        self.assertIn("\u2026", running)
        finished = (3, "Phase 3: User Story 1", [("T040", True, "Write the test"), ("T041", True, "Build it")])
        done = implement.phase_comment(finished, "done", "https://run", "Built it.\n\nAll tests pass.")
        self.assertIn("### \u2705 Phase 3", done)
        self.assertIn("> Built it.\n>\n> All tests pass.\n\n2 tasks (T040\u2013T041) done.", done)
        self.assertIn("Stopped with 1 of 2 tasks", implement.phase_comment(self.PHASE, "stopped", "https://run"))
        partial = implement.phase_comment(self.PHASE, "done", "https://run", "Wrote the test.")
        self.assertIn("1 of 2 tasks (T040\u2013T041) done; the next run continues this phase.", partial)
        self.assertNotIn("\u2705", partial)

    def test_each_run_of_a_phase_has_its_own_comment(self):
        with patch.dict(os.environ, {"GITHUB_RUN_ID": "1"}, clear=True):
            first = implement.phase_marker("example", 3)
        with patch.dict(os.environ, {"GITHUB_RUN_ID": "2"}, clear=True):
            self.assertNotEqual(first, implement.phase_marker("example", 3))

    def test_upsert_edits_the_comment_with_the_marker(self):
        github = sys.modules["github"]

        class FakeGitHub(github.GitHub):
            def __init__(self, comments):
                super().__init__("t", "o/r")
                self.comments, self.calls = comments, []

            def paginate(self, path, key=None):
                return self.comments

            def request(self, method, path, data=None, accept_missing=False):
                self.calls.append((method, path, data["body"]))
                return {}, None

        marker = implement.phase_marker("example", 3)
        fake = FakeGitHub([{"id": 1, "body": "other"}, {"id": 2, "body": marker + "\nold"}])
        fake.upsert_comment(9, marker, "new")
        self.assertEqual([("PATCH", "issues/comments/2", marker + "\nnew")], fake.calls)
        fake = FakeGitHub([{"id": 1, "body": "other"}])
        fake.upsert_comment(9, marker, "new")
        self.assertEqual([("POST", "issues/9/comments", marker + "\nnew")], fake.calls)

    def test_finished_phase_updates_its_comment_with_the_summary(self):
        class FakeGitHub:
            repository = "o/r"

            def __init__(self):
                self.comments, self.dispatched = [], False

            def upsert_comment(self, number, marker, body):
                self.comments.append((number, marker, body))

            def dispatch(self, *args):
                self.dispatched = True

        fake = FakeGitHub()
        values = {"ISSUE": "7", "BRANCH": "specs/example", "DEFAULT_BRANCH": "main", "GITHUB_REF_NAME": "main",
                  "GITHUB_RUN_ID": "55", "PULL_REQUEST": "9", "ACTION": "task", "OPEN": "1", "PHASE": "1", "PUSHED": "abc",
                  "AGENT_RESULT": "success", "AGENT_OUTCOME": "committed", "AGENT_REASON": '"Tested it."'}
        with patch.dict(os.environ, values, clear=True), patch.object(implement, "from_env", return_value=fake), \
                patch.object(implement, "tasks_text", return_value=TASKS.replace("[ ] T002", "[X] T002")):
            implement.finish()
        number, marker, body = fake.comments[0]
        self.assertEqual((9, "<!-- speckit-phase: example 1 run 55 -->"), (number, marker))
        self.assertIn("> Tested it.", body)
        self.assertIn("2 tasks (T001\u2013T002) done.", body)
        self.assertTrue(fake.dispatched)


if __name__ == "__main__":
    unittest.main()
