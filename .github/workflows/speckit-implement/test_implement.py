import importlib.util
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("implement", ROOT / "implement.py")
implement = importlib.util.module_from_spec(spec)
spec.loader.exec_module(implement)
tasks = sys.modules["tasks"]

TASKS = "# Tasks\r\n\r\n## Phase 1: Setup\r\n\r\n- [X] T001 Create it\r\n- [ ] T002 Test it\r\n"


class DecideTests(unittest.TestCase):
    def test_tasks_first_then_converge_then_test(self):
        self.assertEqual(("task", "T002"), implement.decide_action(["T002", "T003"], True, 0))
        self.assertEqual(("converge", "converge"), implement.decide_action([], False, 2))
        self.assertEqual("stop", implement.decide_action([], False, 3)[0])
        self.assertEqual("test", implement.decide_action([], True, 0)[0])


class TasksTests(unittest.TestCase):
    def test_appends_a_new_phase_once_and_keeps_line_endings(self):
        text, ids = tasks.append(TASKS, "Test fixes", ["Fix `platform`"])
        text, more = tasks.append(text, "Test fixes", ["Fix `client`"])
        self.assertEqual((["T003"], ["T004"]), (ids, more))
        self.assertEqual(1, text.count("## Phase 2: Test fixes"))
        self.assertTrue(text.endswith("- [ ] T003 Fix `platform`\r\n- [ ] T004 Fix `client`\r\n"))
        self.assertEqual(["T002", "T003", "T004"], tasks.open_tasks(text))


if __name__ == "__main__":
    unittest.main()
