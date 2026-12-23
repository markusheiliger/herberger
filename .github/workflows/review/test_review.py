import importlib.util
import sys
import unittest
from pathlib import Path
from urllib.parse import parse_qs, unquote

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("review", ROOT / "review.py")
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)


class FakeGitHub:
    repository = "o/r"

    def __init__(self, comments, assignees=("alice",)):
        self.review_comments, self.comments, self.requested = comments, [], []
        self.issue = {"assignees": [{"login": login, "type": "User"} for login in assignees]}

    def paginate(self, path):
        return self.review_comments

    def spec_issues(self):
        return {"x": self.issue}

    def comment(self, number, body):
        self.comments.append(body)

    def request_reviews(self, number, reviewers, log):
        self.requested += reviewers
        return list(reviewers)


def event(login="copilot-pull-request-reviewer[bot]", branch="specs/x"):
    return {"review": {"id": 5, "user": {"login": login}, "html_url": "https://x/pull/9#review-5"},
            "pull_request": {"number": 9, "state": "open",
                             "head": {"ref": branch, "repo": {"full_name": "o/r"}}}}


class ReviewTests(unittest.TestCase):
    def test_findings_become_task_lines_and_people_are_not_requested_yet(self):
        github = FakeGitHub([
            {"body": "Validate the email. It may be empty.\n```suggestion\nx\n```", "html_url": "https://x/c/1"},
            {"body": "Reply", "html_url": "https://x/c/2", "in_reply_to_id": 1},
        ])
        review.handle(github, event(), print)
        self.assertEqual([], github.requested)
        self.assertIn("```\n/task Validate the email. (https://x/c/1)\n```", github.comments[0])
        self.assertIn("1 finding.", github.comments[0])
        self.assertNotIn("`alice`", github.comments[0])
        self.assertIn("lines as one comment and the declined ones with your reasons", github.comments[0])
        self.assertIn(f"]({review.LAUNCHER}ghapp%3A%2F%2Fsession%2Fnew%3F", github.comments[0])

    def test_triage_link_opens_an_interactive_session_on_the_pull_request(self):
        lines = ["/task Validate the email. (https://x/c/1)", "/task Log {{rejected}} (https://x/c/2)"]
        url = review.triage_link("o/r", 9, "x", {"id": 5, "html_url": "https://x/pull/9#review-5"}, lines)
        app_link = unquote(url[len(review.LAUNCHER):])
        path, query = app_link.split("?", 1)
        params = parse_qs(query)
        self.assertEqual("ghapp://session/new", path)
        self.assertEqual((["o/r"], ["9"], ["interactive"]), (params["repo"], params["pr"], params["mode"]))
        prompt = params["prompt"][0]
        self.assertIn("https://x/pull/9#review-5", prompt)
        self.assertIn("```\n" + "\n".join(lines) + "\n```", prompt)
        self.assertIn("gh pr comment 9 --repo o/r --body-file", prompt)
        self.assertIn("Declined findings of Copilot's review https://x/pull/9#review-5:", prompt)

    def test_long_finding_is_shortened(self):
        line = review.finding_line({"body": "a" * 300, "html_url": "u"})
        self.assertEqual(f"/task {'a' * (review.MAX_FINDING - 1)}… (u)", line)

    def test_no_findings_requests_the_assignees(self):
        github = FakeGitHub([])
        review.handle(github, event(), print)
        self.assertEqual(["alice"], github.requested)

    def test_ignores_people_and_other_branches(self):
        for item in (event(login="alice"), event(branch="feature/x")):
            github = FakeGitHub([])
            review.handle(github, item, lambda message: None)
            self.assertEqual(([], []), (github.requested, github.comments))


if __name__ == "__main__":
    unittest.main()
