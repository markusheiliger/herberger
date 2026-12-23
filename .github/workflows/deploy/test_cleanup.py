import importlib.util
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("cleanup", ROOT / "cleanup.py")
cleanup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cleanup)


class CleanupTests(unittest.TestCase):
    def test_only_tagged_preview_groups_are_candidates(self):
        groups = [
            {"name": "rg-herberger-pr-42", "tags": {"herberger-kind": "preview"}},
            {"name": "rg-herberger-pr-43", "tags": {"herberger-kind": "production"}},
            {"name": "rg-herberger-pr-44", "tags": None},
            {"name": "rg-herberger-fc-one", "tags": {"herberger-kind": "preview"}},
            {"name": "rg-herberger-pr-45-extra", "tags": {"herberger-kind": "preview"}},
        ]
        self.assertEqual({42: "rg-herberger-pr-42"}, cleanup.previews(groups))

    def test_sweep_keeps_previews_of_open_pull_requests(self):
        found = {1: "rg-herberger-pr-1", 2: "rg-herberger-pr-2", 3: "rg-herberger-pr-3"}
        self.assertEqual(["rg-herberger-pr-1", "rg-herberger-pr-3"], cleanup.stale(found, lambda pr: pr == 2))


if __name__ == "__main__":
    unittest.main()
