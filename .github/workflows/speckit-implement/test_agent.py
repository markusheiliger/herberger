import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("speckit_agent", ROOT / "agent.py")
agent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(agent)

SPEC = "20261221-210832-herberger-platform"


class AgentTests(unittest.TestCase):
    def test_prompt_renders_every_placeholder(self):
        rendered = agent.render(agent.PROMPT.read_text(encoding="utf-8"), spec=SPEC, mode="task",
                                pull_request="6", repository="o/r", result="/tmp/result.json")
        self.assertIn(f"`{SPEC}`", rendered)
        self.assertIn("/tmp/result.json", rendered)
        with self.assertRaisesRegex(ValueError, "without a value: mode"):
            agent.render("{{spec}} {{ mode }}", spec=SPEC)

    def test_result_file_is_required_and_matches_the_mode(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "result.json"
            with self.assertRaisesRegex(ValueError, "without writing"):
                agent.read_result(path, "task")
            path.write_text(json.dumps({"outcome": "converged"}), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "not one of"):
                agent.read_result(path, "task")
            self.assertEqual(("converged", ""), agent.read_result(path, "converge"))
            path.write_text(json.dumps({"outcome": "noop", "reason": " "}), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "needs a reason"):
                agent.read_result(path, "task")

    def test_refuses_foreign_messages_and_protected_paths(self):
        commits = [("a" * 40, f"{SPEC}: T121 done"), ("b" * 40, "fix stuff")]
        files = ["src/x.cs", ".github/workflows/build-and-test.yml", "workflow-source/agent.py"]
        problems = agent.commit_problems(SPEC, commits, files)
        self.assertEqual(3, len(problems))
        self.assertIn("bbbbbbb", problems[0])
        self.assertEqual([], agent.commit_problems(SPEC, commits[:1], files[:1]))

    def test_outcome_must_match_the_commits(self):
        self.assertTrue(agent.outcome_problems("committed", []))
        self.assertTrue(agent.outcome_problems("noop", [("a" * 40, "x")]))
        self.assertEqual([], agent.outcome_problems("converged", []))


if __name__ == "__main__":
    unittest.main()
