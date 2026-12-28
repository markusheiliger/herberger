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
issue = sys.modules["issue"]


class FakeGitHub(github.GitHub):
    def __init__(self, labels, comments=()):
        super().__init__("token", "o/r")
        self.labels, self.calls, self.comments = labels, [], list(comments)

    def spec_issues(self):
        return {"x": {"number": 7, "labels": [{"name": l} for l in self.labels]}}

    def paginate(self, path, key=None):
        return self.comments

    def request(self, method, path, data=None, accept_missing=False):
        self.calls.append((method, path, data))
        return ({"number": 42} if (method, path) == ("POST", "issues") else {}), None


class FakeContext:
    def __init__(self, labels, comments=()):
        self.github, self.spec, self.branch, self.author = FakeGitHub(labels, comments), "x", "specs/x", "alice"
        self.default_branch = "main"
        self.pull = {"number": 6, "draft": True, "node_id": "PR_6", "head": {"sha": "head"}}
        self.replies, self.following, self.issue_number = [], [], None

    def reply(self, body):
        self.replies.append(body)


RETRY = "T480: quarantine the test, tracked in #<issue>"
BODY = "## Tracking\n\n- **Deferred**: the walkthrough.\n  - nested `code`\n\n## Spec input\n\n### Problem\nSee /tmp/x."
COMMENT = f"/issue  Flaky sign-in tests \n{BODY}\n\n/retry {RETRY}\n"


class CommandsTests(unittest.TestCase):
    def test_parse_keeps_each_commands_lines_as_written(self):
        self.assertEqual([("/retry", "now")], commands.parse(" /Retry now"))
        self.assertEqual([("/retry", "")], commands.parse("/retry"))
        self.assertEqual([], commands.parse("Looks good /retry"))
        self.assertEqual([("/issue", f"Flaky sign-in tests\n{BODY}"), ("/retry", RETRY)],
                         commands.parse("Thanks!\r\n" + COMMENT.replace("\n", "\r\n")))
        self.assertEqual([("/retry", "see\n/tmp/x\n/unknown y")], commands.parse("/retry see\n/tmp/x\n/unknown y"))

    def test_issue_and_retry_are_the_commands(self):
        self.assertEqual({"/issue": ["issue_comment"], "/retry": ["issue_comment"]},
                         {k: v["events"] for k, v in commands.COMMANDS.items()})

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
        self.assertFalse(any(p == "/graphql" for _, p, _ in context.github.calls), "already a draft")
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        context.pull["draft"] = False
        retry.handle(context, "")
        self.assertIn("convertPullRequestToDraft", next(d["query"] for _, p, d in context.github.calls if p == "/graphql"))

    def test_retry_passes_its_note_to_the_next_run(self):
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        retry.handle(context, "T480: quarantine the test,\n tracked in #9.")
        dispatch = next(d for m, p, d in context.github.calls if p.endswith("/dispatches"))
        self.assertEqual("T480: quarantine the test, tracked in #9.", dispatch["inputs"]["note"])
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        retry.handle(context, "")
        dispatch = next(d for m, p, d in context.github.calls if p.endswith("/dispatches"))
        self.assertEqual("", dispatch["inputs"]["note"])
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        retry.handle(context, "x" * (retry.MAX_NOTE + 1))
        self.assertFalse(any(p.endswith("/dispatches") for _, p, _ in context.github.calls))

    def test_issue_creates_the_issue_from_its_lines_and_retry_uses_its_number(self):
        (_, issue_text), (_, retry_text) = commands.parse(COMMENT)
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        context.following = ["/retry"]
        issue.handle(context, issue_text)
        created = next(d for m, p, d in context.github.calls if (m, p) == ("POST", "issues"))
        self.assertEqual({"title": "Flaky sign-in tests", "body": BODY}, created)
        self.assertEqual(["Created the tracking issue #42."], context.replies)
        retry.handle(context, retry_text)
        dispatch = next(d for m, p, d in context.github.calls if p.endswith("/dispatches"))
        self.assertEqual("T480: quarantine the test, tracked in #42", dispatch["inputs"]["note"])

    def test_issue_reuses_only_an_open_issue_with_the_same_title_and_body(self):
        context = FakeContext(["speckit:spec"], [
            {"number": 8, "title": "Flaky sign-in tests", "body": "body", "pull_request": {}},
            {"number": 9, "title": "Flaky sign-in tests", "body": "## Spec\r\n\r\nbody  \r\n"}])
        issue.handle(context, "Flaky sign-in tests\n## Spec\n\nbody")
        self.assertFalse(any(p == "issues" for _, p, _ in context.github.calls))
        self.assertEqual(9, context.issue_number)
        self.assertIn("Use `#9` in your `/retry` note", context.replies[0])
        context = FakeContext(["speckit:spec"], [{"number": 9, "title": "Flaky sign-in tests", "body": "old"}])
        issue.handle(context, "Flaky sign-in tests\nedited body")
        self.assertIn(("POST", "issues", {"title": "Flaky sign-in tests", "body": "edited body"}),
                      context.github.calls)
        self.assertEqual(42, context.issue_number)
        context = FakeContext(["speckit:spec"])
        issue.handle(context, "\nbody only")
        self.assertFalse(any(p == "issues" for _, p, _ in context.github.calls))

    def test_retry_refuses_a_placeholder_without_a_created_issue(self):
        context = FakeContext(["speckit:spec", "speckit:status:failed"])
        retry.handle(context, RETRY)
        self.assertFalse(any(p.endswith("/dispatches") for _, p, _ in context.github.calls))
        self.assertIn("placeholder", context.replies[-1])


if __name__ == "__main__":
    unittest.main()
