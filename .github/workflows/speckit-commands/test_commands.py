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
        self.assertEqual(["pull_request_review_comment"], commands.COMMANDS["/task"]["events"])
        self.assertEqual(["issue_comment"], commands.COMMANDS["/retry"]["events"])

    def test_task_description_names_the_line(self):
        comment = {"path": "src/a.cs", "line": 12, "html_url": "https://x/c/1"}
        self.assertEqual("Validate input (review comment on `src/a.cs` line 12: https://x/c/1)",
                         task.describe("Validate\n input", comment))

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


if __name__ == "__main__":
    unittest.main()
