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
    def __init__(self, labels, pull=None):
        self.labels, self.pull, self.calls = labels, pull, []

    def __call__(self, *args):
        self.calls.append(args)
        if "--paginate" in args:
            return json.dumps({"number": 7, "html_url": "u", "state": "open", "labels": self.labels,
                               "body": dispatch.marker(SPEC_ID)}) + "\n"
        if args[1].startswith("repos/{owner}/{repo}/pulls"):
            return json.dumps(self.pull) if self.pull else ""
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

    def test_github_resets_a_status_left_by_a_pull_request_closed_without_merging(self):
        gh = FakeGh(["speckit:spec", "speckit:status:implementing"],
                    pull={"number": 8, "state": "closed", "merged_at": None})
        result = dispatch.run("github", SPEC_ID, gh, environ={})
        delete = ("api", "-X", "DELETE", "repos/{owner}/{repo}/issues/7/labels/speckit:status:implementing")
        ready = ("api", "-X", "POST", "repos/{owner}/{repo}/issues/7/labels", "-f", "labels[]=speckit:status:ready")
        request = ("api", "-X", "POST", "repos/{owner}/{repo}/issues/7/labels",
                   "-f", "labels[]=speckit:implement:github")
        self.assertLess(gh.calls.index(delete), gh.calls.index(request))
        self.assertLess(gh.calls.index(ready), gh.calls.index(request))
        self.assertEqual(["speckit:spec", "speckit:status:ready", "speckit:implement:github"], result["labels"])
        self.assertFalse(result["implementing"])

    def test_github_keeps_the_status_while_the_pull_request_is_open(self):
        gh = FakeGh(["speckit:spec", "speckit:status:implementing"],
                    pull={"number": 8, "state": "open", "merged_at": None})
        result = dispatch.run("github", SPEC_ID, gh, environ={})
        self.assertFalse([c for c in gh.calls if "-X" in c and "DELETE" in c])
        self.assertEqual(["speckit:spec", "speckit:status:implementing", "speckit:implement:github"],
                         result["labels"])
        self.assertTrue(result["implementing"])

    def test_does_nothing_inside_github_actions(self):
        gh = FakeGh([])
        result = dispatch.run("local", SPEC_ID, gh, environ={"GITHUB_ACTIONS": "true"})
        self.assertEqual(("skipped", []), (result["status"], gh.calls))


if __name__ == "__main__":
    unittest.main()
