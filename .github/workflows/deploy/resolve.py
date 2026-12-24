"""Decide what the Deploy workflow deploys, from a Build run.

The target follows from the run GitHub reports, never from the code it built:

  started by      Build run                        target       stamps                 environment
  workflow_run    workflow_dispatch on a branch of this     preview      pr-<number>            TEST
                  repo whose pull request is open and the
                  run built its newest commit
  workflow_dispatch  push to the default branch            production   every production stamp PROD
                  (RUN_ID input)                                         (or STAMP only)

Anything else deploys nothing. Every deployment is a full one. A run that didn't build the Platform
image because the Platform didn't change uses the image of the newest successful push build of the
default branch, which contains the same Platform code.

stamps.json holds the preview settings and the production stamps:
  {"preview": {"location", "vmSize"},
   "production": [{"name", "location", "vmSize", "clubName", "firstAdministratorEmail",
                   "smtp": {"host", "port", "username", "from", "useStartTls"}}]}
A production stamp's SMTP password is the PROD environment secret SMTP_PASSWORD_<NAME>, with the
name in upper case and dashes as underscores.

Writes target, environment, sha, pr, image-artifact, tag and stamps (JSON) to GITHUB_OUTPUT and a
title to GITHUB_STEP_SUMMARY.

Environment: GITHUB_EVENT_NAME, GITHUB_REPOSITORY, RUN_ID, STAMP, DEFAULT_BRANCH, GH_TOKEN,
GITHUB_OUTPUT, GITHUB_STEP_SUMMARY.
Standard library only; needs the GitHub CLI.
"""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

STAMPS = Path(".github/workflows/deploy/stamps.json")
BUILD = ".github/workflows/build.yml"
ARTIFACT = "platform-image"
PREVIEW_EMAIL = "administrator@preview.herberger.test"
NAME = re.compile(r"^[a-z][a-z0-9-]{1,28}[a-z0-9]$")
REQUIRED = ("name", "location", "vmSize", "clubName", "firstAdministratorEmail")


def gh(path):
    result = subprocess.run(["gh", "api", path], capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        raise RuntimeError(f"gh api {path} failed: {result.stderr.strip()}")
    return json.loads(result.stdout)


def preview_stamp(pr, config):
    settings = config["preview"]
    return {"name": f"pr-{pr}", "kind": "preview", "pr": pr, "location": settings["location"],
            "vmSize": settings["vmSize"], "clubName": f"Preview of pull request #{pr}",
            "firstAdministratorEmail": PREVIEW_EMAIL,
            "smtp": {"host": "mailpit", "port": 1025, "username": "",
                     "from": "platform@preview.herberger.test", "useStartTls": False}}


def validate(stamp):
    """Stamp settings end up single-quoted in the stamp's operator.env."""
    if not NAME.match(str(stamp.get("name", ""))):
        raise ValueError(f"Invalid stamp name {stamp.get('name')!r}: use 3-30 lowercase letters, digits and dashes.")
    smtp = stamp.get("smtp") or {}
    missing = [key for key in REQUIRED if not stamp.get(key)] + [f"smtp.{key}" for key in ("host", "from")
                                                                 if not smtp.get(key)]
    if missing:
        raise ValueError(f"Stamp {stamp['name']} has no {', '.join(missing)}.")
    for value in [*(stamp[key] for key in REQUIRED), *smtp.values()]:
        if any(character in str(value) for character in "'\r\n"):
            raise ValueError(f"Stamp {stamp['name']}: settings must not contain quotes or line breaks.")


def production_stamps(config, only=""):
    stamps = [dict(stamp, kind="production", smtpSecret="SMTP_PASSWORD_" + str(stamp.get("name", "")).upper().replace("-", "_"))
              for stamp in config.get("production", [])]
    for stamp in stamps:
        validate(stamp)
    names = [stamp["name"] for stamp in stamps]
    if len(names) != len(set(names)):
        raise ValueError("stamps.json names a production stamp twice.")
    if only:
        stamps = [stamp for stamp in stamps if stamp["name"] == only]
        if not stamps:
            raise ValueError(f"Unknown production stamp {only!r}. Known: {', '.join(names) or 'none'}.")
    if not stamps:
        raise ValueError(f"No production stamps in {STAMPS}.")
    return stamps


def decide(event_name, run, repository, default_branch, open_pulls, config, only=""):
    """Return the deployment for a Build run, or a reason why there is none."""
    if run.get("path") != BUILD:
        return {"reason": f"run {run.get('id')} is not a {BUILD} run"}
    if run.get("conclusion") != "success":
        return {"reason": f"run {run['id']} did not succeed"}
    if run.get("head_repository", {}).get("full_name") != repository:
        return {"reason": "the run built code from another repository"}
    sha = run["head_sha"]
    if event_name == "workflow_dispatch":
        if run.get("event") != "push" or run.get("head_branch") != default_branch:
            return {"reason": f"production only deploys push builds of {default_branch}"}
        return {"target": "production", "environment": "PROD", "sha": sha, "pr": "",
                "stamps": production_stamps(config, only)}
    if event_name == "workflow_run" and run.get("event") == "workflow_dispatch":
        pulls = [pull for pull in open_pulls if pull["head"]["sha"] == sha]
        if not pulls:
            return {"reason": "the pull request is closed or has newer commits"}
        pr = pulls[0]["number"]
        return {"target": "preview", "environment": "TEST", "sha": sha, "pr": str(pr),
                "stamps": [preview_stamp(pr, config)]}
    return {"reason": f"{run.get('event')} builds are not deployed automatically"}


def image_artifact(repository, run_id):
    artifacts = gh(f"repos/{repository}/actions/runs/{run_id}/artifacts?name={ARTIFACT}")["artifacts"]
    return next((artifact for artifact in artifacts if not artifact["expired"]), None)


def image(repository, run, default_branch):
    """The run whose Platform image to deploy and its artifact: this run, or the newest push build of the
    default branch."""
    artifact = image_artifact(repository, run["id"])
    if artifact:
        return run, artifact
    runs = gh(f"repos/{repository}/actions/workflows/build.yml/runs"
              f"?branch={default_branch}&event=push&status=success&per_page=20")["workflow_runs"]
    for candidate in runs:
        artifact = image_artifact(repository, candidate["id"])
        if artifact:
            return candidate, artifact
    raise RuntimeError(f"No Platform image found in run {run['id']} or recent push builds of {default_branch}.")


def main():
    repository = os.environ["GITHUB_REPOSITORY"]
    event_name = os.environ.get("GITHUB_EVENT_NAME", "")
    default_branch = os.environ.get("DEFAULT_BRANCH") or "main"
    run_id = os.environ.get("RUN_ID", "").strip()
    outputs = {"target": "", "environment": "", "sha": "", "pr": "", "image-artifact": "", "tag": "", "stamps": "[]"}
    try:
        if not run_id.isdigit():
            raise ValueError(f"Invalid run ID {run_id!r}.")
        run = gh(f"repos/{repository}/actions/runs/{run_id}")
        pulls = []
        if run.get("event") == "workflow_dispatch" and run.get("head_repository", {}).get("full_name") == repository:
            owner = repository.split("/")[0]
            pulls = gh(f"repos/{repository}/pulls?state=open&head={owner}:{run['head_branch']}")
        config = json.loads(STAMPS.read_text(encoding="utf-8"))
        decision = decide(event_name, run, repository, default_branch, pulls, config, os.environ.get("STAMP", "").strip())
        if "reason" in decision:
            if event_name == "workflow_dispatch":
                raise ValueError(f"Nothing to deploy: {decision['reason']}.")
            print(f"Nothing to deploy: {decision['reason']}.")
            title = "Nothing to deploy"
        else:
            build, artifact = image(repository, run, default_branch)
            outputs.update(target=decision["target"], environment=decision["environment"], sha=decision["sha"],
                           pr=decision["pr"], stamps=json.dumps(decision["stamps"], separators=(",", ":")))
            outputs["image-artifact"] = str(artifact["id"])
            outputs["tag"] = build["head_sha"][:12]
            names = ", ".join(stamp["name"] for stamp in decision["stamps"])
            print(f"{decision['target']}: {names} in {decision['environment']}, image of run {build['id']}")
            title = f"{decision['target'].capitalize()} - {names}"
    except (ValueError, RuntimeError) as error:
        print(f"error: {error}")
        return 1
    if os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as handle:
            handle.writelines(f"{key}={value}\n" for key, value in outputs.items())
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            handle.write(f"## Deploy - {title}\n\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
