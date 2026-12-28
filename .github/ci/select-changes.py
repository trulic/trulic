import json
import os
from pathlib import Path
import subprocess
import sys


WEBSITE_PREFIXES = ("website/", "eng/website/", ".github/actions/verify-website/")

WEBSITE_FILES = {
    ".github/workflows/deploy-website.yml",
    ".github/workflows/stable-website.yml",
    ".github/workflows/website.yml",
    ".github/workflows/dotnet-tests.yml",
}

DOGFOOD_PREFIXES = (
    *WEBSITE_PREFIXES,
    "src/Trulic.Compiler/",
    "src/Trulic.Verification/",
    "src/Trulic.Verification.Execution/",
    "src/Trulic.Runtime/",
    "src/Trulic.Cli/",
    "docs/generated/",
    "examples/",
    "patterns/",
    "samples/",
    "stdlib/",
)

DOGFOOD_FILES = {
    "trulic.json",
    "src/Directory.Build.props",
    "src/Directory.Build.targets",
    "src/Directory.Packages.props",
    "src/Z3Acquisition.targets",
    "global.json",
    "nuget.config",
    *WEBSITE_FILES,
}


def select(paths, event="pull_request"):
    if event not in ("pull_request", "push"):
        return True, True, True, True
    net = docs = extension = dogfood = False
    for path in paths:
        extension |= path.startswith(("vscode-extension/", "src/Trulic.Compiler/")) or path == "README.md"
        if path.endswith(".trulic"):
            net = extension = dogfood = True
        elif path.endswith(".impl.cs"):
            net = dogfood = True
        elif path == "vscode-extension/schemas/trulic.schema.json":
            net = True
        elif path.startswith(DOGFOOD_PREFIXES) or path in DOGFOOD_FILES or path.endswith(("/trulic.json", "/mutation-baseline.json")):
            # A workspace member's settings and baseline (ADR-0050) change what the dogfood build checks.
            net = dogfood = True
        elif path.startswith(("src/", "eng/")):
            net = True
        elif path.startswith("vscode-extension/"):
            extension = True
            docs = True
        elif path == "THIRD-PARTY-NOTICES.md":
            net = extension = True
        elif path.startswith("docs/guide/"):
            # The CLI embeds these files, and its tests check what it prints.
            net = True
        elif path.endswith(".md"):
            docs = True
        elif path.startswith("docs/"):
            net = True
        elif path.startswith(".github/"):
            net = True
            extension |= path.startswith((".github/ci/", ".github/actions/")) or path == ".github/workflows/extension.yml"
            dogfood |= path.startswith((".github/ci/", ".github/actions/"))
        elif path in ("stryker-config.json", "stryker-runtime-config.json"):
            net = True
        elif path.startswith(".config/"):
            net = dogfood = True
        elif path.startswith((".agents/", ".claude/", ".cursor/")) or path == "skills-lock.json":
            pass
        else:
            net = extension = dogfood = True
    return net, docs, extension, dogfood


def decode_paths(raw):
    return raw.decode("utf-8").rstrip("\0").split("\0") if raw else []


def changed_paths(revision):
    # Disable rename detection so both the removed and added paths select lanes.
    return decode_paths(subprocess.check_output([
        "git", "diff", "--name-only", "--no-renames", "-z", revision, "--",
    ]))


def website_changed(paths):
    return any(path.startswith(WEBSITE_PREFIXES) or path in WEBSITE_FILES for path in paths)


def main():
    event = os.environ["GITHUB_EVENT_NAME"]
    paths = []
    if event in ("pull_request", "push"):
        payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        if event == "pull_request":
            pr = payload["pull_request"]
            revision = f'{pr["base"]["sha"]}...{pr["head"]["sha"]}'
        elif payload.get("forced") or payload["before"] == "0" * 40:
            # The previous tip can be absent from a checkout after a force push.
            revision = None
            event = "workflow_dispatch"
        else:
            revision = f'{payload["before"]}..{payload["after"]}'
        if revision is not None:
            paths = changed_paths(revision)
    result = dict(zip(("net", "docs", "extension", "dogfood"), select(paths, event)))
    result["website"] = event == "workflow_dispatch" or website_changed(paths)
    result["run"] = result[os.environ["CI_LANE"]]
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        for lane, enabled in result.items():
            output.write(f"{lane}={str(enabled).lower()}\n")
    print(json.dumps(result))


if __name__ == "__main__":
    if sys.argv[1:2] == ["--website-changed"]:
        print(str(website_changed(changed_paths(sys.argv[2]))).lower())
    else:
        main()
