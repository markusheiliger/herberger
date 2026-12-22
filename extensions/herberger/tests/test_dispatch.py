import importlib.util
import json
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parent.parent / "scripts" / "dispatch.py"
spec = importlib.util.spec_from_file_location("dispatch", SCRIPT)
dispatch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dispatch)

SPEC_ID = "20261222-081627-add-coach-client"


class FakeGh:
    def __init__(self, labels):
        self.labels, self.calls = labels, []

    def __call__(self, *args):
        self.calls.append(args)
        if "--paginate" in args:
            return json.dumps({"number": 7, "html_url": "u", "state": "open", "labels": self.labels,
                               "body": dispatch.marker(SPEC_ID)}) + "\n"
        return "octocat\n" if args[1] == "user" else ""


class DispatchTests(unittest.TestCase):
    def test_github_replaces_the_local_label(self):
        gh = FakeGh(["speckit:spec", "speckit:implement:local"])
        result = dispatch.run("github", SPEC_ID, gh, environ={})
        self.assertIn(("api", "-X", "POST", "repos/{owner}/{repo}/issues/7/labels",
                       "-f", "labels[]=speckit:implement:github"), gh.calls)
        self.assertIn(("api", "-X", "DELETE", "repos/{owner}/{repo}/issues/7/labels/speckit:implement:local"),
                      gh.calls)
        self.assertEqual(["speckit:spec", "speckit:implement:github"], result["labels"])

    def test_does_nothing_inside_github_actions(self):
        gh = FakeGh([])
        result = dispatch.run("local", SPEC_ID, gh, environ={"GITHUB_ACTIONS": "true"})
        self.assertEqual(("skipped", []), (result["status"], gh.calls))


if __name__ == "__main__":
    unittest.main()
