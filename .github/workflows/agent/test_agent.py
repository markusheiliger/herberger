import importlib.util
import json
import os
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("speckit_agent", ROOT / "agent.py")
agent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(agent)

SPEC = "20261221-210832-herberger-platform"


class AgentTests(unittest.TestCase):
    def test_every_purpose_prompt_includes_the_rules_and_fills_every_placeholder(self):
        values = {"spec": SPEC, "pull_request": "6", "repository": "o/r", "result": "/tmp/r.json",
                  "note": "T480: quarantine the test, tracked in #9."}
        fix = {"failures": "- `dotnet test`", "commits": "abc1234 x", "attempt": 1, "attempts": 2}
        for purpose in ("implement", "converge", "fix", "merge", "analyze"):
            with self.subTest(purpose=purpose):
                extra = {"fix": fix, "merge": {"default_branch": "main", "conflicts": "- `a`"},
                         "analyze": {"run_id": "1", "failed": "- `platform`"}}.get(purpose, {})
                rendered = agent.prompt(purpose, **values, **extra)
                self.assertIn(f"`{SPEC}`", rendered)
                self.assertIn("/tmp/r.json", rendered)
                self.assertIn("Never ask questions", rendered)
                self.assertIn("T480: quarantine the test, tracked in #9.", rendered)
        with self.assertRaisesRegex(ValueError, "without a value: attempt"):
            agent.prompt("fix", **values, failures="x", commits="x", attempts=2)

    def test_result_file_is_required_and_matches_the_purpose(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "result.json"
            with self.assertRaisesRegex(ValueError, "without writing"):
                agent.read_result(path, "implement")
            path.write_text(json.dumps({"outcome": "converged"}), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "not one of"):
                agent.read_result(path, "implement")
            self.assertEqual(("converged", "", []), agent.read_result(path, "converge"))
            path.write_text(json.dumps({"outcome": "noop", "reason": " "}), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "needs a reason"):
                agent.read_result(path, "implement")
            path.write_text(json.dumps({"outcome": "failing", "failures": [{"tests": ["A"]}]}),
                            encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "needs `failures`"):
                agent.read_result(path, "fix")

    def test_suggested_retry_note_is_one_line_or_empty(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "result.json"
            self.assertEqual("", agent.read_retry(path))
            path.write_text(json.dumps({"outcome": "noop", "reason": "x"}), encoding="utf-8")
            self.assertEqual("", agent.read_retry(path))
            path.write_text(json.dumps({"outcome": "noop", "reason": "x",
                                        "retry": " T480: quarantine,\n tracked in #<issue> "}), encoding="utf-8")
            self.assertEqual("T480: quarantine, tracked in #<issue>", agent.read_retry(path))
            self.assertIsNone(agent.read_issue(path))
            path.write_text(json.dumps({"outcome": "noop", "reason": "x", "retry": "r",
                                        "issue": {"title": " Flaky\n tests ", "body": "## Spec input\n"}}),
                            encoding="utf-8")
            self.assertEqual({"title": "Flaky tests", "body": "## Spec input"}, agent.read_issue(path))
            path.write_text(json.dumps({"outcome": "noop", "reason": "x", "issue": {"title": "x", "body": " "}}),
                            encoding="utf-8")
            self.assertIsNone(agent.read_issue(path))

    def test_failing_phase_gets_fresh_fix_sessions_with_only_the_failures(self):
        failing = ("failing", "red", [{"command": "dotnet test", "tests": ["T1"], "error": "boom"}])
        calls = []

        def start(results):
            def run_one(purpose, name, values):
                calls.append((purpose, name, values))
                return results.pop(0)
            return run_one

        outcome, _, fixes = agent.run_sessions(
            "implement", start([failing, ("committed", "green", [])]), lambda: "abc1234 T1")
        self.assertEqual(("committed", 1), (outcome, fixes))
        self.assertEqual(("fix", "fix-1"), calls[1][:2])
        self.assertIn("`dotnet test`: boom", calls[1][2]["failures"])
        self.assertIn("  - T1", calls[1][2]["failures"])
        self.assertEqual("abc1234 T1", calls[1][2]["commits"])

        calls.clear()
        outcome, reason, fixes = agent.run_sessions(
            "implement", start([failing] * (agent.MAX_FIX_SESSIONS + 1)), lambda: "")
        self.assertEqual(("noop", agent.MAX_FIX_SESSIONS), (outcome, fixes))
        self.assertIn("still fail", reason)
        self.assertIn("dotnet test", reason)
        self.assertEqual(agent.MAX_FIX_SESSIONS + 1, len(calls))

    def test_finds_test_files_by_path(self):
        for path in ("src/platform/tests/A.cs", "src/client/a.test.ts", "src/client/e2e/a.spec.ts",
                     "test_x.py", "src/Herberger.Platform.Tests/A.cs", "src/FooTests.cs"):
            self.assertTrue(agent.is_test_path(path), path)
        for path in ("src/latest.cs", "specs/x/tasks.md", "src/contest/a.cs"):
            self.assertFalse(agent.is_test_path(path), path)

    def test_session_may_write_its_result_folder_outside_the_checkout(self):
        out = Path(tempfile.gettempdir()) / "speckit-agent"
        command = agent.copilot_command("prompt", out / "session-converge.md", "auto")
        self.assertIn(f"--add-dir={out}", command)

    def test_credit_cap_is_optional_and_must_be_positive_and_finite(self):
        command = agent.copilot_command("prompt", "session.md", "auto")
        self.assertNotIn("--max-ai-credits", command)
        capped = agent.copilot_command("prompt", "session.md", "auto", "12.5")
        self.assertEqual(["--max-ai-credits", "12.5"], capped[-2:])
        for invalid in ("0", "-1", "NaN", "Infinity", "invalid"):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                agent.validate_ai_credit_cap(invalid)

    def test_noop_discards_local_commits_and_untracked_files(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            subprocess.run(["git", "init", "-q", str(root)], check=True)
            subprocess.run(["git", "-C", str(root), "config", "user.name", "Test"], check=True)
            subprocess.run(["git", "-C", str(root), "config", "user.email", "test@example.com"], check=True)
            (root / "file.txt").write_text("base", encoding="utf-8")
            subprocess.run(["git", "-C", str(root), "add", "file.txt"], check=True)
            subprocess.run(["git", "-C", str(root), "commit", "-qm", "base"], check=True)
            base = subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"], check=True,
                                  capture_output=True, text=True).stdout.strip()
            (root / "file.txt").write_text("partial work", encoding="utf-8")
            subprocess.run(["git", "-C", str(root), "commit", "-qam", "partial"], check=True)
            (root / "untracked.txt").write_text("partial", encoding="utf-8")
            original = os.getcwd()
            try:
                os.chdir(temp)
                agent.discard_local_work(base)
            finally:
                os.chdir(original)
            self.assertEqual(base, subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"], check=True,
                                                  capture_output=True, text=True).stdout.strip())
            self.assertFalse((root / "untracked.txt").exists())

    def test_refuses_commits_without_the_spec_trailer_and_protected_paths(self):
        commits = [("a" * 40, "T121 Done", f"T121 Done\n\nT121 [US1] Do it\n\nSpec: {SPEC}\n"),
                   ("b" * 40, "Fix stuff", "Fix stuff\n\nSpec: other-spec\n"),
                   ("c" * 40, f"{SPEC}: T122 old style", f"{SPEC}: T122 old style\n")]
        files = ["src/x.cs", ".github/workflows/build.yml", "workflow-source/agent.py",
                 "actions-source/src/platform/actions/prepare/action.yml"]
        problems = agent.commit_problems(SPEC, commits, files)
        self.assertEqual(5, len(problems))
        self.assertIn("bbbbbbb", problems[0])
        self.assertIn("ccccccc", problems[1])
        self.assertEqual([], agent.commit_problems(SPEC, commits[:1], files[:1]))

    def test_reads_subject_and_full_message_of_each_commit(self):
        with tempfile.TemporaryDirectory() as temp:
            run = lambda *args: subprocess.run(["git", "-C", temp, *args], check=True,
                                               capture_output=True, text=True).stdout.strip()
            run("init", "-q")
            run("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "base")
            base = run("rev-parse", "HEAD")
            run("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty",
                "-m", "T143 Extend responses", "-m", "T143 [US2] Extend responses in src/x.cs",
                "-m", f"Spec: {SPEC}")
            original = os.getcwd()
            try:
                os.chdir(temp)
                commits, _ = agent.commits_between(base, "HEAD")
            finally:
                os.chdir(original)
            self.assertEqual(1, len(commits))
            self.assertEqual("T143 Extend responses", commits[0][1])
            self.assertTrue(agent.has_spec_trailer(SPEC, commits[0][2]))

    def test_outcome_must_match_the_commits(self):
        self.assertTrue(agent.outcome_problems("committed", []))
        self.assertTrue(agent.outcome_problems("noop", [("a" * 40, "x", "x")]))
        self.assertEqual([], agent.outcome_problems("converged", []))
        self.assertEqual([], agent.outcome_problems("environment", []))

    def test_analysis_may_only_change_the_spec_tasks(self):
        tasks_md = f"specs/{SPEC}/tasks.md"
        self.assertEqual([], agent.mode_problems("analyze", SPEC, [tasks_md]))
        self.assertEqual(1, len(agent.mode_problems("analyze", SPEC, [tasks_md, "src/x.cs"])))
        self.assertEqual([], agent.mode_problems("task", SPEC, [tasks_md, "src/x.cs"]))

    def test_implementation_only_checks_off_tasks_in_the_spec_folder(self):
        tasks_md, research = f"specs/{SPEC}/tasks.md", f"specs/{SPEC}/research.md"
        problems = agent.mode_problems("task", SPEC, [research, f"specs/{SPEC}/contracts/api.md", "src/x.cs"])
        self.assertEqual(2, len(problems))
        self.assertIn("research.md", problems[1])
        before = "## Phase 1\r\n\r\n- [ ] T001 A\r\n- [ ] T002 B\r\n"
        for after, ok in (("## Phase 1\r\n\r\n- [X] T001 A\r\n- [x] T002 B\r\n", True),
                          ("## Phase 1\r\n\r\n- [X] T001 A changed\r\n- [ ] T002 B\r\n", False),
                          (before + "- [ ] T003 C\r\n", False),
                          (before.replace("Phase 1", "Phase 1 (done)"), False)):
            with patch.object(agent, "show", side_effect=lambda commit, path: before if commit == "base" else after):
                self.assertEqual(ok, not agent.mode_problems("task", SPEC, [tasks_md], "base", "tip"), after)
        with patch.object(agent, "show", side_effect=lambda commit, path: "- [X] T001 A\n" if commit == "base"
                          else "- [ ] T001 A\n"):
            self.assertTrue(agent.mode_problems("task", SPEC, [tasks_md], "base", "tip"))

    def test_review_fixes_may_correct_the_spec_documents(self):
        tasks_md, research = f"specs/{SPEC}/tasks.md", f"specs/{SPEC}/research.md"
        for title, allowed in (("Review fixes", True), ("Convergence", False)):
            before = f"## Phase 1: Setup\n\n- [X] T001 A\n\n## Phase 2: {title}\n\n- [ ] T002 B\n"
            after = before.replace("[ ] T002", "[X] T002")
            with patch.object(agent, "show", side_effect=lambda commit, path: before if commit == "base" else after):
                problems = agent.mode_problems("task", SPEC, [tasks_md, research, "specs/other/plan.md"], "base", "tip")
            self.assertEqual(1 if allowed else 2, len(problems), title)
            self.assertIn("other/plan.md", problems[-1])

    def test_converge_may_only_append_tasks_and_keep_learnings(self):
        tasks_md, learnings = f"specs/{SPEC}/tasks.md", f"specs/{SPEC}/learnings.md"
        ledger = f"specs/{SPEC}/ledger.md"
        self.assertEqual([], agent.mode_problems("converge", SPEC, [tasks_md, learnings, ledger]))
        self.assertEqual([], agent.mode_problems("converge", SPEC, [learnings]))
        self.assertEqual(1, len(agent.mode_problems("analyze", SPEC, [tasks_md, ledger])))
        problems = agent.mode_problems("converge", SPEC, [learnings, f"specs/{SPEC}/spec.md", "src/x.cs"])
        self.assertEqual(2, len(problems))
        self.assertIn("spec.md", problems[0])
        self.assertEqual(1, len(agent.mode_problems("analyze", SPEC, [tasks_md, learnings])))
        before = "## Phase 1\r\n\r\n- [ ] T001 A\r\n"
        rewritten = before.replace("T001 A", "T001 B") + "- [ ] T002 C\r\n"
        with patch.object(agent, "show", side_effect=lambda commit, path: before if commit == "base" else rewritten):
            self.assertIn("changed existing content",
                          agent.mode_problems("converge", SPEC, [tasks_md], "base", "tip")[0])

    def test_analysis_may_only_append_to_tasks(self):
        before = "## Phase 1\r\n\r\n- [ ] T001 A\r\n"
        self.assertTrue(agent.appends_only(before, before))
        self.assertTrue(agent.appends_only(before, before + "\r\n## Phase 2: Test fixes\r\n\r\n- [ ] T002 B\r\n"))
        self.assertFalse(agent.appends_only(before, before.replace("[ ] T001", "[X] T001") + "- [ ] T002 B\r\n"))
        self.assertFalse(agent.appends_only(before, before[:-2] + "\n\n- [ ] T002 B\n"), "rewrote the final CRLF")
        self.assertFalse(agent.appends_only(before, before[:-2] + "- [ ] T002 B\r\n"), "removed the final line break")
        unterminated = before[:-2]
        self.assertTrue(agent.appends_only(unterminated, unterminated + "\r\n- [ ] T002 B\r\n"))
        self.assertFalse(agent.appends_only(unterminated, unterminated + " changed\r\n"), "extended the last line")

    def test_appended_tasks_form_one_new_phase(self):
        before = "## Phase 1: Setup\r\n\r\n- [X] T001 A\r\n\r\n## Phase 2: Convergence\r\n\r\n- [X] T002 B\r\n"

        def problems(added, title="Test fixes"):
            return agent.appended_phase_problems("the analysis", title, before, before + added)

        self.assertEqual([], problems(""))
        self.assertEqual([], problems("\r\n## Phase 3: Test fixes\r\n\r\n- [ ] T003 C\r\n- [ ] T004 D\r\n"))
        self.assertEqual([], problems("\r\n## Phase 3: Convergence\r\n\r\n- [ ] T003 C\r\n", "Convergence"))
        self.assertIn("exactly one", problems("- [ ] T003 C\r\n")[0], "tasks added to the last phase")
        self.assertIn("exactly one", problems("\r\n## Phase 3: Test fixes\r\n\r\n- [ ] T003 C\r\n"
                                              "\r\n## Phase 4: Test fixes\r\n\r\n- [ ] T004 D\r\n")[0])
        self.assertIn("Phase 3: Test fixes", problems("\r\n## Phase 4: Test fixes\r\n\r\n- [ ] T003 C\r\n")[0])
        self.assertIn("Phase 3: Test fixes", problems("\r\n## Phase 3: Fixes\r\n\r\n- [ ] T003 C\r\n")[0])
        self.assertIn("without tasks", problems("\r\n## Phase 3: Test fixes\r\n")[0])
        self.assertIn("after T002", problems("\r\n## Phase 3: Test fixes\r\n\r\n- [X] T003 C\r\n")[0])
        self.assertIn("after T002", problems("\r\n## Phase 3: Test fixes\r\n\r\n- [ ] T002 C\r\n")[0])
        tasks_md = f"specs/{SPEC}/tasks.md"
        with patch.object(agent, "show", side_effect=lambda commit, path: before if commit == "base"
                          else before + "- [ ] T003 C\r\n"):
            self.assertIn("exactly one", agent.mode_problems("analyze", SPEC, [tasks_md], "base", "tip")[0])

    def test_job_logs_allow_and_strip_terminal_escape_sequences(self):
        with patch.object(agent, "gh", return_value="\x1b[31m  1 failed\x1b[0m\n\x1b]8;;url\x07link\x1b]8;;\x07\n") as gh:
            self.assertEqual("  1 failed\nlink\n", agent.job_log("o/r", 5))
        self.assertIn("--allow-escape-sequences", gh.call_args.args)

    def test_failed_test_jobs_skip_the_changes_job_and_other_stages(self):
        jobs = [{"name": name, "conclusion": conclusion} for name, conclusion in [
            ("test / changes", "failure"), ("test / client", "failure"), ("test / platform", "failure"),
            ("test / staff", "success"), ("analyze / agent", "failure"), ("decide", "failure")]]
        self.assertEqual(["client", "platform"], sorted(agent.failed_test_jobs(jobs)))

    def test_merge_result_must_be_one_clean_merge_commit_with_the_trailer(self):
        with tempfile.TemporaryDirectory() as temp:
            run = lambda *args: subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@t", "-C", temp,
                                                *args], check=True, capture_output=True, text=True).stdout.strip()
            write = lambda name, text: (Path(temp) / name).write_text(text, encoding="utf-8")
            run("init", "-q", "-b", "main")
            write("a.md", "base\n")
            run("add", "a.md")
            run("commit", "-qm", "base")
            run("switch", "-qc", "spec")
            write("a.md", "spec\n")
            run("commit", "-qam", "spec")
            base = run("rev-parse", "HEAD")
            run("switch", "-q", "main")
            write("a.md", "main\n")
            run("commit", "-qam", "main")
            upstream = run("rev-parse", "HEAD")
            run("switch", "-q", "spec")
            original = os.getcwd()
            try:
                os.chdir(temp)
                self.assertEqual(["a.md"], agent.start_merge(upstream))
                write("a.md", "<<<<<<< HEAD\nspec\n=======\nmain\n>>>>>>> main\n")
                run("commit", "-qam", "Merge main", "-m", f"Spec: {SPEC}")
                markers = agent.merge_problems(SPEC, base, upstream, run("rev-parse", "HEAD"))
                run("reset", "-q", "--hard", base)
                agent.start_merge(upstream)
                write("a.md", "spec and main\n")
                run("commit", "-qam", "Merge main", "-m", f"Spec: {SPEC}")
                clean = agent.merge_problems(SPEC, base, upstream, run("rev-parse", "HEAD"))
                run("commit", "-q", "--allow-empty", "-m", "extra", "-m", f"Spec: {SPEC}")
                extra = agent.merge_problems(SPEC, base, upstream, run("rev-parse", "HEAD"))
            finally:
                os.chdir(original)
            self.assertEqual(["`a.md` still has conflict markers."], markers)
            self.assertEqual([], clean)
            self.assertIn("not one merge commit", extra[0])


if __name__ == "__main__":
    unittest.main()
