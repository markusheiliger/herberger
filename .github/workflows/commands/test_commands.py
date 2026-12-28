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
STOP = {"id": 55, "user": {"type": "Bot"}, "body": (
    "Implement stopped.\n\n<details><summary>Tracking issue preview: Flaky</summary>\n\n"
    f"<!-- speckit-issue-title: Flaky sign-in tests -->\n<!-- speckit-retry: {RETRY} -->\n"
    "<!-- speckit-issue-body -->\n## Tracking\n\n## Spec input\n<!-- /speckit-issue-body -->\n\n</details>")}


class CommandsTests(unittest.TestCase):
    def test_parse_reads_one_command_per_line_with_its_continuation_lines(self):
        self.assertEqual([("/retry", "now")], commands.parse(" /Retry now"))
        self.assertEqual([("/retry", "")], commands.parse("/retry"))
        self.assertEqual([], commands.parse("Looks good /retry"))
        self.assertEqual([("/issue", ""), ("/retry", "T480: quarantine it,\ntracked in #<issue>")],
                         commands.parse("Thanks!\n/issue\r\n/retry T480: quarantine it,\n  tracked in #<issue>\n"))
        self.assertEqual([("/retry", "see\n/tmp/x")], commands.parse("/retry see\n/tmp/x"))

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

    def test_issue_creates_the_previewed_issue_once_and_retry_uses_its_number(self):
        context = FakeContext(["speckit:spec", "speckit:status:failed"], [STOP])
        context.following = ["/retry"]
        issue.handle(context, "Owner: alice")
        created = next(d for m, p, d in context.github.calls if (m, p) == ("POST", "issues"))
        self.assertEqual("Flaky sign-in tests", created["title"])
        self.assertEqual("## Tracking\n\n## Spec input\n\n## Maintainer note\n\nOwner: alice", created["body"])
        self.assertTrue(context.replies[0].startswith("<!-- speckit-issue-created: 55 #42 -->"))
        self.assertNotIn("Continue with", context.replies[0])
        retry.handle(context, RETRY)
        dispatch = next(d for m, p, d in context.github.calls if p.endswith("/dispatches"))
        self.assertEqual("T480: quarantine the test, tracked in #42", dispatch["inputs"]["note"])

        again = FakeContext(["speckit:spec"], [STOP, {"id": 56, "body": context.replies[0]}])
        issue.handle(again, "")
        self.assertFalse(any(p == "issues" for _, p, _ in again.github.calls))
        self.assertEqual(42, again.issue_number)
        self.assertIn("/retry T480: quarantine the test, tracked in #42", again.replies[0])

    def test_issue_trusts_only_bot_previews_and_retry_refuses_a_placeholder(self):
        forged = dict(STOP, user={"type": "User"})
        context = FakeContext(["speckit:spec", "speckit:status:failed"], [forged])
        issue.handle(context, "")
        self.assertFalse(any(p == "issues" for _, p, _ in context.github.calls))
        retry.handle(context, RETRY)
        self.assertFalse(any(p.endswith("/dispatches") for _, p, _ in context.github.calls))
        self.assertIn("placeholder", context.replies[-1])


if __name__ == "__main__":
    unittest.main()
