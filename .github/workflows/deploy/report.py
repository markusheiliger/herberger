"""Show a preview deployment's result on its pull request as the commit status "Deploy / preview".

Runs triggered by workflow_run don't appear among a pull request's checks, so the Deploy workflow
sets this status on the commit it deployed. It links to the preview when the deployment succeeded
and to the workflow run otherwise.

Environment: GITHUB_REPOSITORY, SHA, RESULT (the platform job's result), URL, RUN_URL, GH_TOKEN.
Standard library only; needs the GitHub CLI.
"""

import os
import subprocess
import sys

CONTEXT = "Deploy / preview"


def status(result, url, run_url):
    if result == "success":
        return "success", url, "The preview is running"
    if result == "cancelled":
        return "error", run_url, "The deployment was cancelled"
    return "failure", run_url, "The deployment failed"


def main():
    state, target, description = status(os.environ.get("RESULT", ""), os.environ.get("URL", ""),
                                        os.environ["RUN_URL"])
    command = ["gh", "api", "--method", "POST", f"repos/{os.environ['GITHUB_REPOSITORY']}/statuses/{os.environ['SHA']}",
               "-f", f"state={state}", "-f", f"target_url={target}", "-f", f"description={description}",
               "-f", f"context={CONTEXT}"]
    result = subprocess.run(command, capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        print(f"error: setting the commit status failed: {result.stderr.strip()}")
        return 1
    print(f"{CONTEXT}: {state} {target}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
