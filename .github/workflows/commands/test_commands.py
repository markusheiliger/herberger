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
        self.pull = {"number": 6, "draft": True, "node_id": "PR_6", "head": {"sha": "head"}}
        self.replies = []

    def reply(self, body):
        self.replies.append(body)


class CommandsTests(unittest.TestCase):
    def test_parse_takes_the_first_word(self):
        self.assertEqual(("/retry", "now"), commands.parse(" /Retry now"))
        self.assertEqual(("/retry", ""), commands.parse("/retry"))
        self.assertEqual((None, None), commands.parse("Looks good /retry"))

    def test_only_retry_remains(self):
        self.assertEqual({"/retry": ["issue_comment"]}, {k: v["events"] for k, v in commands.COMMANDS.items()})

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


if __name__ == "__main__":
    unittest.main()
