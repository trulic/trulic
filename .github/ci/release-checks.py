import json
import os
import subprocess


SUITES = {
    "Trulic.Compiler.Tests": [
        ("unit-tests (1/2)", "Unit Tests"),
        ("unit-tests (2/2)", "Unit Tests"),
    ],
    "Trulic.Analyzers.Tests": [
        ("unit-tests (2/2)", "Host Analyzer Tests"),
    ],
    "Trulic.AspNetCore.Tests": [
        ("unit-tests (2/2)", "ASP.NET Core Tests"),
    ],
    "Trulic.HostTesting.Tests": [
        ("unit-tests (2/2)", "Host Testing Tests"),
    ],
    "Trulic.Compiler.Tests.E2E": [
        ("e2e-tests (1/3)", "E2E Tests"),
        ("e2e-tests (2/3)", "E2E Tests"),
        ("e2e-tests (3/3)", "E2E Tests"),
    ],
    "Trulic.Lsp.Tests": [
        ("lsp-tests (1/2)", "LSP Tests"),
        ("lsp-tests (2/2)", "LSP Tests"),
    ],
    "Trulic.Cli.Tests": [
        ("cli-tests (1/2)", "CLI Tests"),
        ("cli-tests (2/2)", "CLI Tests"),
    ],
    "Trulic.Verification.Tests": [
        ("verification-tests (1/4)", "Verification Tests"),
        ("verification-tests (2/4)", "Verification Tests"),
        ("verification-tests (3/4)", "Verification Tests"),
        ("verification-tests (4/4)", "Verification Tests"),
    ],
    "Trulic.Testing.Tests": [
        ("main-gates (1/2)", "Testing framework Tests (dogfood gate)"),
        ("main-gates (2/2)", "Testing framework Tests (dogfood gate)"),
    ],
}

EXTENSION = {
    "Type-check": "lint",
    "Unit tests": "test",
    "Bundle (smoke)": "compile",
}


def actions(path, key):
    endpoint = f"repos/{os.environ['GITHUB_REPOSITORY']}/actions/{path}"
    pages = subprocess.check_output(["gh", "api", "--paginate", "--slurp", endpoint])
    return [item for page in json.loads(pages) for item in page[key]]


def passed(item):
    return item["status"] == "completed" and item["conclusion"] == "success"


def results(workflow, sha):
    # A PR run can report the head SHA while checkout tests the merge commit.
    runs = actions(f"workflows/{workflow}/runs?head_sha={sha}&per_page=100", "workflow_runs")
    evidence = {}
    for run in runs:
        if (run["head_sha"] != sha or run["event"] not in ("push", "workflow_dispatch")
                or run["status"] != "completed" or run["conclusion"] not in ("success", "failure")):
            continue
        for job in actions(f"runs/{run['id']}/jobs?per_page=100", "jobs"):
            if job["head_sha"] == sha and passed(job):
                for step in job["steps"]:
                    if passed(step):
                        evidence.setdefault((job["name"], step["name"]), job["html_url"])
    return evidence


def main():
    sha = os.environ["RELEASE_SHA"]
    if subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() != sha:
        raise SystemExit(f"Expected the release checkout at {sha}")

    net = results("dotnet-tests.yml", sha)
    extension = results("extension.yml", sha)
    jobs = actions(f"runs/{os.environ['GITHUB_RUN_ID']}/jobs", "jobs")
    build = next(job["html_url"] for job in jobs if job["name"] == os.environ["GITHUB_JOB"])
    os.environ.pop("GH_TOKEN", None)

    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        print(f"## Release checks for `{sha}`\n", file=summary)

        def record(name, prior):
            link = f"[CI]({prior})" if prior else f"[Build]({build})"
            print(f"- {name} — {link}", file=summary)

        for suite, keys in SUITES.items():
            priors = [net.get(key) for key in keys]
            prior = priors[0] if all(priors) else None
            if not prior:
                env = os.environ.copy()
                if suite == "Trulic.Compiler.Tests.E2E":
                    env["TZ"] = "UTC"
                if suite == "Trulic.Verification.Tests":
                    env["TRULIC_SMT_SOLVER"] = "cross-check"
                subprocess.run(["bash", ".github/ci/test-suite.sh", suite], env=env, check=True)
            record(suite, prior)

        for step, script in EXTENSION.items():
            prior = extension.get(("extension", step))
            if not prior:
                subprocess.run(["npm", "run", script], cwd="vscode-extension", check=True)
            record(f"Extension {step}", prior)


if __name__ == "__main__":
    main()
