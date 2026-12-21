import json
import os
import subprocess


repo = os.environ["GITHUB_REPOSITORY"]


def api(path):
    return json.loads(subprocess.check_output(["gh", "api", f"repos/{repo}/actions/{path}"]))


def green(workflow, sha):
    runs = api(f"workflows/{workflow}/runs?branch=main&event=push&head_sha={sha}")
    return any(run["head_sha"] == sha and run["conclusion"] == "success"
               for run in runs["workflow_runs"])


def select():
    # A scheduled run's head can be newer than the commit that passed both workflows.
    history = subprocess.check_output(["git", "rev-list", "--first-parent", "HEAD"], text=True)
    for sha in history.splitlines():
        if not subprocess.check_output(["git", "ls-tree", sha, ".github/workflows/nightly.yml"]):
            break
        artifacts = api(f"artifacts?name=trulic-nightly-{sha}")
        for artifact in artifacts["artifacts"]:
            run = api(f"runs/{artifact['workflow_run']['id']}")
            if (run["path"] == ".github/workflows/nightly.yml" and run["head_branch"] == "main"
                    and run["event"] in ("schedule", "workflow_dispatch") and run["conclusion"] == "success"):
                if artifact["expired"]:
                    return ""
                return f"previous={run['html_url']}/artifacts/{artifact['id']}"
        if green("dotnet-tests.yml", sha) and green("extension.yml", sha):
            return f"sha={sha}"
    return ""


with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
    selection = select()
    if selection:
        print(selection, file=output)
    else:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
            print("No new commit has passed both workflows. No nightly is available.", file=summary)
