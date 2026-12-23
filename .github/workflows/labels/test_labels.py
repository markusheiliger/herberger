import importlib.util
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("labels", ROOT / "labels.py")
labels = importlib.util.module_from_spec(spec)
spec.loader.exec_module(labels)


class LabelsTests(unittest.TestCase):
    def test_removes_other_values_of_the_same_group_only(self):
        current = ["speckit:spec", "speckit:implement:local", "speckit:status:ready", "bug"]
        self.assertEqual(["speckit:implement:local"], labels.conflicting("speckit:implement:github", current))
        self.assertEqual(["speckit:status:ready"],
                         labels.conflicting("speckit:status:failed", current + ["speckit:status:failed"]))

    def test_ignores_single_level_and_foreign_labels(self):
        self.assertEqual([], labels.conflicting("speckit:spec", ["speckit:spec", "speckit:status:ready"]))
        self.assertEqual([], labels.conflicting("area:ui", ["area:ui", "area:api"]))


if __name__ == "__main__":
    unittest.main()
