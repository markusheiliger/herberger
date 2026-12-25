import importlib.util
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("commands", ROOT / "commands.py")
commands = importlib.util.module_from_spec(spec)
spec.loader.exec_module(commands)
github = sys.modules["github"]
retry = sys.modules["retry"]
task = sys.modules["task"]
handover = sys.modules["handover"]


class FakeGitHub(github.GitHub):
    def __init__(self, labels):
        super().__init__("token", "o/r")
        self.labels, self.calls = labels, []

    def spec_issues(self):
        return {"x": {"number": 7, "labels": [{"name": l} for l in self.labels]}}

    def request(self, method, path, data=None, accept_missing=False):
        self.calls.append((method, path, data))
        return {}, None


class FakeContext:
    def __init__(self, labels):
        self.github, self.spec, self.branch, self.author = FakeGitHub(labels), "x", "specs/x", "alice"
        self.default_branch = "main"
        self.replies = []

    def reply(self, body):
        self.replies.append(body)


class CommandsTests(unittest.TestCase):
    def test_parse_takes_the_first_word(self):
        self.assertEqual(("/task", "Check the input\nand log it"), commands.parse(" /Task Check the input\nand log it"))
        self.assertEqual(("/retry", ""), commands.parse("/retry"))
        self.assertEqual((None, None), commands.parse("Looks good /task"))

    def test_commands_accept_only_their_events(self):
        self.assertEqual(["pull_request_review_comment", "issue_comment"], commands.COMMANDS["/task"]["events"])
        self.assertEqual(["issue_comment"], commands.COMMANDS["/retry"]["events"])
        self.assertEqual(["issue_comment"], commands.COMMANDS["/handover"]["events"])

    def test_task_splits_one_task_per_command_line(self):
        body = "/task Validate the input\n  and log it\n/TASK Rename `x` (https://x/c/1)\n/task"
        self.assertEqual(["Validate the input and log it", "Rename `x` (https://x/c/1)", ""], task.split(body))
        self.assertEqual([], task.split("Looks good"))

    def test_task_description_names_the_line(self):
        comment = {"path": "src/a.cs", "line": 12, "html_url": "https://x/c/1"}
        self.assertEqual("Validate input (review comment on `src/a.cs` line 12: https://x/c/1)",
                         task.describe("Validate\n input", comment))
        self.assertEqual("Validate input (pull request comment: https://x/c/2)",
                         task.describe("Validate input", {"html_url": "https://x/c/2"}))

    def test_bare_task_reply_adopts_the_review_comment_without_code(self):
        parent = {"path": "src/a.cs", "line": 3, "html_url": "https://x/c/1",
                  "body": "Check for null here.\n\n```suggestion\nif (x is null) return;\n```\nThanks"}

        class ReplyContext(FakeContext):
            event_name = "pull_request_review_comment"
            comment = {"body": "/task", "in_reply_to_id": 1, "html_url": "https://x/c/2"}

        context = ReplyContext([])
        context.github.get = lambda path: parent if path == "pulls/comments/1" else None
        self.assertEqual(["Check for null here. Thanks (review comment on `src/a.cs` line 3: https://x/c/1)"],
                         task.descriptions(context))
        context.event_name = "issue_comment"
        self.assertEqual([], task.descriptions(context))

    def test_retry_only_resumes_a_failed_spec(self):
        context = FakeContext(["speckit:spec", "speckit:status:implementing"])
        retry.handle(context, "")
        self.assertEqual([], context.github.calls)
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        retry.handle(context, "")
        self.assertIn(("PUT", "issues/7/labels", {"labels": ["speckit:spec", "speckit:status:implementing"]}),
                      context.github.calls)
        dispatch = next(d for m, p, d in context.github.calls if p.endswith("/dispatches"))
        self.assertEqual(("main", "specs/x", "0"),
                         (dispatch["ref"], dispatch["inputs"]["branch"], dispatch["inputs"]["fix_round"]))
        self.assertNotIn("converge_round", dispatch["inputs"])

    def test_handover_needs_a_reason_and_current_copilot_findings(self):
        class HandoverGitHub:
            def __init__(self, commit="head", findings=1):
                self.commit, self.findings, self.requested = commit, findings, []

            def paginate(self, path):
                if path.endswith("/comments?per_page=100"):
                    return [{"id": i} for i in range(self.findings)] + [{"id": 9, "in_reply_to_id": 1}]
                return [{"id": 1, "user": {"login": "copilot-pull-request-reviewer[bot]"}, "commit_id": "old"},
                        {"id": 2, "user": {"login": "alice"}, "commit_id": self.commit},
                        {"id": 3, "user": {"login": "copilot-pull-request-reviewer[bot]"},
                         "commit_id": self.commit, "html_url": "https://x/r/3"}]

            def spec_issues(self):
                return {"x": {"assignees": [{"login": "alice", "type": "User"}]}}

            def request_reviews(self, number, reviewers, log):
                self.requested += reviewers
                return list(reviewers)

        def run(text, draft=False, **values):
            context = FakeContext([])
            context.github = HandoverGitHub(**values)
            context.pull = {"number": 6, "draft": draft, "head": {"sha": "head"}}
            context.log = lambda message: None
            handover.handle(context, text)
            return context.github.requested, context.replies[0]

        self.assertIn("/handover", run("  ")[1])
        self.assertIn("still running", run("Fine", draft=True)[1])
        self.assertIn("latest changes", run("Fine", commit="other")[1])
        self.assertIn("no findings", run("Fine", findings=0)[1])
        requested, reply = run("Style  only")
        self.assertEqual(["alice"], requested)
        self.assertIn("@alice handed over without fixing the 1 finding of [Copilot's review](https://x/r/3)", reply)
        self.assertIn("**Reason:** Style only", reply)


if __name__ == "__main__":
    unittest.main()
