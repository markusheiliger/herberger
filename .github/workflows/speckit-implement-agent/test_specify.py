import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("specify_prepare", ROOT / "specify.py")
specify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(specify)


class SpecifyTests(unittest.TestCase):
    def test_reads_the_initialized_spec_kit_version(self):
        self.assertEqual("1.4.8", specify.spec_kit_version('{"version": "1.4.8", "integration": "copilot"}'))
        with self.assertRaisesRegex(ValueError, "no valid Spec Kit version"):
            specify.spec_kit_version('{"integration": "copilot"}')

    def test_reports_only_installed_extensions_that_differ_from_their_source(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for ext_id, installed_text in (("same", "a"), ("changed", "old"), ("absent", None)):
                source = root / "extensions" / ext_id
                source.mkdir(parents=True)
                (source / "extension.yml").write_text(f"extension:\n  id: \"{ext_id}\"\n", encoding="utf-8")
                (source / "command.md").write_text("a" if ext_id != "changed" else "new", encoding="utf-8")
                if installed_text is not None:
                    installed = root / ".specify" / "extensions" / ext_id
                    installed.mkdir(parents=True)
                    (installed / "extension.yml").write_text(f"extension:\n  id: \"{ext_id}\"\n", encoding="utf-8")
                    (installed / "command.md").write_text(installed_text, encoding="utf-8")
            registry = {"extensions": {"same": {}, "changed": {}}}
            (root / ".specify" / "extensions" / ".registry").write_text(json.dumps(registry), encoding="utf-8")
            self.assertEqual(["changed"], specify.stale_extensions(root, specify.load_sync()))


if __name__ == "__main__":
    unittest.main()
