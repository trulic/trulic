"""Pair the newest verified nightly guides with the download from the same run."""

from datetime import datetime, timedelta, timezone
from io import BytesIO
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from zipfile import ZipFile


def api(path):
    endpoint = f"repos/{os.environ['GITHUB_REPOSITORY']}/actions/{path}"
    return subprocess.check_output(["gh", "api", endpoint])


def latest():
    since = (datetime.now(timezone.utc) - timedelta(days=30)).date()
    query = f"branch=main&status=success&created=%3E%3D{since}&per_page=100"
    page = 1
    while True:
        runs = json.loads(api(f"workflows/nightly.yml/runs?{query}&page={page}"))["workflow_runs"]
        for run in runs:
            if run["event"] not in ("schedule", "workflow_dispatch"):
                continue
            artifacts = json.loads(api(f"runs/{run['id']}/artifacts?per_page=100"))["artifacts"]
            for build in artifacts:
                match = re.fullmatch("trulic-nightly-([0-9a-f]{40})", build["name"])
                if not match:
                    continue
                sha = match[1]
                guide = next((a for a in artifacts if a["name"] == f"trulic-guides-{sha}"), None)
                if build["expired"] or not guide or guide["expired"]:
                    return
                return sha, guide["id"], f"{run['html_url']}/artifacts/{build['id']}"
            # A run can reuse an earlier nightly without a new upload.
        if len(runs) < 100:
            return
        page += 1


def prepare(sha, artifact, download, tag):
    subprocess.run(["git", "merge-base", "--is-ancestor", sha, "HEAD"], check=True)
    with ZipFile(BytesIO(api(f"artifacts/{artifact}/zip"))) as archive:
        guide = json.loads(archive.read("nightly-guides.json"))
    if guide["ref"] != sha:
        raise SystemExit("The guide and nightly commits differ.")

    # A patch can change a guide on the maintenance branch alone, or backport a change from main.
    changed = {page["file"] for page in guide["pages"] if "file" in page}
    for revision in (f"{tag}...{sha}", f"{tag}..{sha}"):
        files = subprocess.check_output(["git", "diff", "--name-only", "--no-renames", revision, "--", "docs/guide"], text=True)
        changed.intersection_update(files.splitlines())
    if not changed:
        return

    path = Path(os.environ["RUNNER_TEMP"]) / "nightly-guides.json"
    path.write_text(json.dumps({**guide, "download": download}))
    with open(os.environ["GITHUB_ENV"], "a") as env:
        print(f"TRULIC_NIGHTLY_GUIDES={path}", file=env)


if __name__ == "__main__":
    selected = latest()
    if selected and len(sys.argv) > 1:
        prepare(*selected, sys.argv[1])
    print(selected[1] if selected else "none")
