import importlib.util
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("changes", ROOT / "changes.py")
changes = importlib.util.module_from_spec(spec)
spec.loader.exec_module(changes)

KNOWN = ["client", "platform", "staff"]


class ChangesTests(unittest.TestCase):
    def test_selects_by_value(self):
        self.assertEqual(KNOWN, changes.select("*", KNOWN, lambda: []))
        self.assertEqual(["client", "platform"], changes.select(" platform, client ", KNOWN, lambda: []))
        self.assertEqual(["staff"], changes.select("", KNOWN, lambda: ["src/staff/sdk/a.cs", "README.md"]))
        with self.assertRaises(ValueError):
            changes.select("platfrom", KNOWN, lambda: [])

    def test_shared_changes_run_every_block(self):
        self.assertEqual(KNOWN, changes.affected(["src/shared/platform-api/openapi.yaml"], KNOWN))
        self.assertEqual(KNOWN, changes.affected(["global.json"], KNOWN))
        self.assertEqual([], changes.affected(["specs/x/spec.md", ".github/workflows/speckit-sync.yml"], KNOWN))

    def test_every_block_has_a_job_and_its_actions(self):
        repo = ROOT.parent.parent.parent
        workflow = (repo / ".github/workflows/build-and-test.yml").read_text(encoding="utf-8")
        self.assertEqual([], sorted(set(changes.blocks(repo)) - changes.jobs(workflow)))
        self.assertEqual([], changes.missing_actions(repo, changes.blocks(repo)))


if __name__ == "__main__":
    unittest.main()
