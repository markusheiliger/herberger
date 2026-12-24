import importlib.util
import unittest
from unittest.mock import patch

from pathlib import Path

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("resolve", ROOT / "resolve.py")
resolve = importlib.util.module_from_spec(spec)
spec.loader.exec_module(resolve)

REPO = "octo/herberger"
CONFIG = {
    "preview": {"location": "westeurope", "vmSize": "Standard_B2s"},
    "production": [
        {"name": "fc-one", "location": "westeurope", "vmSize": "Standard_B2ms", "clubName": "FC One",
         "firstAdministratorEmail": "admin@fc-one.example", "smtp": {"host": "smtp.example", "from": "p@fc-one.example"}},
        {"name": "fc-two", "location": "northeurope", "vmSize": "Standard_B2ms", "clubName": "FC Two",
         "firstAdministratorEmail": "admin@fc-two.example", "smtp": {"host": "smtp.example", "from": "p@fc-two.example"}},
    ],
}


def run(**changes):
    value = {"id": 7, "path": resolve.BUILD, "conclusion": "success", "event": "workflow_dispatch",
             "head_branch": "feature", "head_sha": "a" * 40, "head_repository": {"full_name": REPO}}
    value.update(changes)
    return value


def pull(number, sha):
    return {"number": number, "head": {"sha": sha}}


class DecideTests(unittest.TestCase):
    def test_open_pull_request_build_becomes_its_preview_in_test(self):
        decision = resolve.decide("workflow_run", run(), REPO, "main", [pull(42, "a" * 40)], CONFIG)
        self.assertEqual(("preview", "TEST", "42"), (decision["target"], decision["environment"], decision["pr"]))
        stamp = decision["stamps"][0]
        self.assertEqual(("pr-42", "preview", 42, "mailpit"), (stamp["name"], stamp["kind"], stamp["pr"], stamp["smtp"]["host"]))

    def test_outdated_or_closed_pull_request_deploys_nothing(self):
        self.assertIn("reason", resolve.decide("workflow_run", run(), REPO, "main", [pull(42, "b" * 40)], CONFIG))
        self.assertIn("reason", resolve.decide("workflow_run", run(), REPO, "main", [], CONFIG))

    def test_builds_not_started_by_hand_deploy_no_preview(self):
        for event in ("pull_request", "workflow_call", "push"):
            with self.subTest(event=event):
                self.assertIn("reason", resolve.decide("workflow_run", run(event=event), REPO, "main",
                                                       [pull(42, "a" * 40)], CONFIG))

    def test_untrusted_or_failed_runs_deploy_nothing(self):
        pulls = [pull(42, "a" * 40)]
        for changed in ({"head_repository": {"full_name": "fork/herberger"}}, {"conclusion": "failure"},
                        {"path": ".github/workflows/other.yml"}):
            with self.subTest(changed=changed):
                self.assertIn("reason", resolve.decide("workflow_run", run(**changed), REPO, "main", pulls, CONFIG))

    def test_main_builds_reach_production_only_by_hand(self):
        main = run(event="push", head_branch="main")
        self.assertIn("reason", resolve.decide("workflow_run", main, REPO, "main", [], CONFIG))
        decision = resolve.decide("workflow_dispatch", main, REPO, "main", [], CONFIG)
        self.assertEqual(("production", "PROD"), (decision["target"], decision["environment"]))
        self.assertEqual(["SMTP_PASSWORD_FC_ONE", "SMTP_PASSWORD_FC_TWO"],
                         [stamp["smtpSecret"] for stamp in decision["stamps"]])
        only = resolve.decide("workflow_dispatch", main, REPO, "main", [], CONFIG, "fc-two")
        self.assertEqual(["fc-two"], [stamp["name"] for stamp in only["stamps"]])

    def test_production_rejects_other_builds_and_unknown_stamps(self):
        for changed in ({}, {"event": "push", "head_branch": "feature"}):
            with self.subTest(changed=changed):
                self.assertIn("reason", resolve.decide("workflow_dispatch", run(**changed), REPO, "main", [], CONFIG))
        main = run(event="push", head_branch="main")
        with self.assertRaises(ValueError):
            resolve.decide("workflow_dispatch", main, REPO, "main", [], CONFIG, "fc-three")
        with self.assertRaises(ValueError):
            resolve.decide("workflow_dispatch", main, REPO, "main", [], {"preview": CONFIG["preview"], "production": []})


class ImageTests(unittest.TestCase):
    def test_uses_the_newest_main_build_when_the_run_has_no_platform_image(self):
        main_runs = {"workflow_runs": [{"id": 5, "head_sha": "c" * 40}, {"id": 4, "head_sha": "d" * 40}]}
        artifact = lambda repo, run_id: {"id": run_id * 100} if run_id == 4 else None
        with patch.object(resolve, "image_artifact", side_effect=artifact), \
                patch.object(resolve, "gh", return_value=main_runs):
            build, found = resolve.image(REPO, run(), "main")
            self.assertEqual((4, 400), (build["id"], found["id"]))
        with patch.object(resolve, "image_artifact", return_value={"id": 1}):
            self.assertEqual(7, resolve.image(REPO, run(), "main")[0]["id"])

    def test_ignores_expired_artifacts(self):
        artifacts = {"artifacts": [{"id": 1, "expired": True}, {"id": 2, "expired": False}]}
        with patch.object(resolve, "gh", return_value=artifacts):
            self.assertEqual(2, resolve.image_artifact(REPO, 7)["id"])

    def test_stamps_file_is_valid(self):
        config = __import__("json").loads((ROOT / "stamps.json").read_text(encoding="utf-8"))
        self.assertTrue(config["preview"]["location"] and config["preview"]["vmSize"])
        self.assertIsInstance(config["production"], list)


class ValidateTests(unittest.TestCase):
    def test_rejects_names_and_settings_that_break_the_deployment(self):
        good = CONFIG["production"][0]
        resolve.validate(good)
        for changed in ({"name": "FC_One"}, {"clubName": "FC 'One'"}, {"clubName": ""},
                        {"smtp": {"host": "smtp.example"}}, {"smtp": {**good["smtp"], "from": "a\nb"}}):
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                resolve.validate({**good, **changed})


if __name__ == "__main__":
    unittest.main()
