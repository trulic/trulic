#!/usr/bin/env python3
"""Build one application with the last public packages and with candidate packages, and compare its decisions (#1848).

    python3 eng/upgrade/check.py FEED OUTPUT

FEED is a folder with the candidate packages. OUTPUT is a new folder for the builds and report.md.
expected.json holds the decisions that the rule must give. baseline.json pins the public packages. After a release,
replace its version and hashes with those of the new packages on NuGet.org.

The rule, the inputs, the SDK and the machine are the same in each build. The rule reads no clock.
"""
import hashlib
import io
import json
import os
import platform
import re
import shutil
import subprocess
import sys
from contextlib import redirect_stdout
from pathlib import Path
from xml.sax.saxutils import quoteattr

HERE = Path(__file__).resolve().parent
NUGET = "https://api.nuget.org/v3/index.json"
PACKAGES = ("Trulic.Cli", "Trulic.Runtime", "Trulic.SourceGenerator")
GUIDE = "Domain/docs/generated/Shop.Refunds.md"
RULE = "/declarations/function/526566756e64"


class Unavailable(Exception):
    """A step of a build that gave no result."""


class Build:
    """The application in a folder of its own, with its own package cache."""

    def __init__(self, title, folder, feed, version, edit=None, migration=None):
        self.title, self.folder, self.version = title, folder, version
        self.decisions, self.hashes, self.problems = {}, {}, []
        self.verified = False
        shutil.copytree(HERE / "app", folder)
        if edit:
            rule = folder / "Domain/Refunds.trulic"
            text = rule.read_text()
            assert text.count(edit[0]) == 1, edit
            rule.write_text(text.replace(*edit))
        (folder / "nuget.config").write_text(f"""<configuration>
  <packageSources><clear /><add key="trulic" value={quoteattr(feed)} /><add key="platform" value="{NUGET}" /></packageSources>
  <packageSourceMapping>
    <packageSource key="trulic"><package pattern="Trulic.*" /></packageSource>
    <packageSource key="platform"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""")
        if migration:
            domain = folder / "Domain/Refunds.trulic"
            domain.write_text(domain.read_text() + "\nunion RefundInput(Request, Integer)\n")
            host = folder / "Host/Program.cs"
            host.write_text(host.read_text() + """
_ = new global::Shop.Refunds.RefundInputWireForm();
ElapsedDays limit = 30L;
if (limit.Value != 30L || !RefundsFunctions.Refund(new Request(limit)).Match(approved => approved, _ => false))
    throw new InvalidOperationException("The trusted limit must give approval on day 30.");
""")
        steps = [self.install]
        if migration == "apply":
            steps.append(self.migrate)
        for step in [*steps, self.verify, self.decide]:
            try:
                step()
            except Unavailable as problem:
                self.problems.append(f"{step.__name__}: {problem}")
        self.hashes = {name: hashlib.sha256(path.read_bytes()).hexdigest() for name in PACKAGES
                       for path in folder.glob(f"**/{name.lower()}.{version}.nupkg")}
        for path in sorted(folder.glob(f"**/trulic.cli.*.{version}.nupkg")):
            rid = path.name.removeprefix("trulic.cli.").removesuffix(f".{version}.nupkg")
            self.hashes[f"Trulic.Cli.{rid}"] = hashlib.sha256(path.read_bytes()).hexdigest()

    def install(self):
        self.run("dotnet", "tool", "install", "Trulic.Cli", "--version", self.version, "--tool-path", "tool", "--configfile", "nuget.config")

    def migrate(self):
        if not (self.folder / "tool/trulic").exists():
            raise Unavailable("no candidate CLI")
        args = (self.folder / "tool/trulic", "migrate", "--from", "0.4", "--to", "0.5", "--host", "../Host")
        host = self.folder / "Host/Program.cs"
        source = host.read_text()
        preview = self.run(*args, cwd="Domain")
        print(f"```text\n{preview.strip()}\n```\n")
        token = re.search(r"--apply ([A-F0-9]+)", preview)
        if not token or "0.4 implicitly converted this value to Shop.Refunds.ElapsedDays" not in preview or host.read_text() != source:
            raise Unavailable("expected a preview with a rename and a question about ElapsedDays")
        applied = self.run(*args, "--apply", token[1], cwd="Domain")
        print(f"```text\n{applied.strip()}\n```\n")
        if host.read_text() != source.replace("RefundInputWireForm", "__Trulic11RefundInputWireForm"):
            raise Unavailable("expected only the converter name to change")
        if "--apply" in self.run(*args, cwd="Domain"):
            raise Unavailable("a second preview proposes another edit")
        print("The sample author chooses a cast for the trusted constant of 30 days. User input still goes through Create.\n")
        host.write_text(host.read_text().replace("limit = 30L", "limit = (ElapsedDays)30L"))

    def verify(self):
        if not (self.folder / "tool/trulic").exists():
            raise Unavailable("no guide, because the CLI is not installed")
        self.run(self.folder / "tool/trulic", "compile", cwd="Domain")
        self.verified = True

    def decide(self):
        self.run("dotnet", "build", "Host", "-c", "Release", f"-p:TrulicPackageVersion={self.version}")
        output = self.run("dotnet", "Host/bin/Release/net11.0/Host.dll", *EXPECTED)
        self.decisions = dict(line.split("\t", 1) for line in output.splitlines() if "\t" in line)

    def run(self, *command, cwd="."):
        environment = {name: value for name, value in os.environ.items() if not name.startswith(("NUGET_", "MSBuild", "MinVer"))}
        environment |= {"NUGET_PACKAGES": str(self.folder / "packages"), "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1",
                        "MSBUILDDISABLENODEREUSE": "1", "NO_COLOR": "1"}
        done = subprocess.run([str(part) for part in command], cwd=self.folder / cwd, env=environment, text=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        shown = " ".join(Path(command[0]).name if i == 0 else str(part) for i, part in enumerate(command))
        with open(self.folder / "log.txt", "a") as log:
            log.write(f"$ {shown}\n{done.stdout}\n")
        if done.returncode:
            errors = [line.strip() for line in done.stdout.splitlines() if re.search(r"\b(error|ERR|FAIL|failed)\b", line, re.IGNORECASE)]
            raise Unavailable(f"`{shown}` exited with {done.returncode}: {(errors or ['no error line'])[0]}")
        return done.stdout


def decisions(old, new):
    """The cases of two builds, each beside the expectation, and the names of the cases that changed."""
    counts = {"unchanged": 0, "changed": 0, "unavailable": 0}
    changed = []
    print(f"| Day | Expected | {old.title} | {new.title} | |\n|---:|---|---|---|---|")
    for case, expected in EXPECTED.items():
        before, after = (build.decisions.get(case) for build in (old, new))
        state = "unavailable" if before is None or after is None else "unchanged" if before == after else "changed"
        counts[state] += 1
        if state == "changed":
            changed.append(case)
        print(f"| {case} | {expected} | {before or '–'} | {after or '–'} | {state} |")
    assert sum(counts.values()) == len(EXPECTED)
    print(f"\n{', '.join(f'{count} {state}' for state, count in counts.items())}: {len(EXPECTED)} cases.\n")
    return changed


def evidence(old, new, tool, expect_loss=False):
    """The reason to refuse the evidence of the new build, as `trulic compare` of the candidate reports it."""
    if not (old.verified and new.verified and tool.exists()):
        print(f"The evidence is unavailable, because {'the candidate has no CLI' if not tool.exists() else 'one of the builds has no verified guide'}.\n")
        return f"the evidence of {old.title} and {new.title} is not compared"
    done = subprocess.run([str(tool), "compare", *(str((build.folder / GUIDE).with_name("docs.json").relative_to(OUTPUT)) for build in (old, new))],
                          cwd=OUTPUT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=os.environ | {"NO_COLOR": "1"})
    print(f"```text\n{done.stdout.strip()}\n```\n")
    if expect_loss:
        summary = "1 lost, 0 changed, 0 unmatched. 5 claims kept their evidence, and 0 are new."
        if (done.returncode != 1 or not done.stdout.rstrip().endswith("\n" + summary)
                or '"refund window": (Request { Days: 29 }) == true   (verified)' not in done.stdout):
            return "the missing example must lose one claim without a change of decision"
        return None
    return f"{new.title} lost evidence of {old.title}, or the comparison found no match for a claim" if done.returncode else None


def main():
    baseline = json.loads((HERE / "baseline.json").read_text())
    feed = Path(sys.argv[1]).resolve()
    version, = (match.group(1) for path in feed.glob("Trulic.Cli.*.nupkg")
                if (match := re.fullmatch(r"Trulic\.Cli\.(\d.+)\.nupkg", path.name)))
    OUTPUT.mkdir(parents=True)

    old = Build(baseline["version"], OUTPUT / "old", NUGET, baseline["version"])
    again = Build(f"{baseline['version']} again", OUTPUT / "again", NUGET, baseline["version"])
    new = Build(version, OUTPUT / "new", str(feed), version)
    exclusive = Build(f"{version} with `< 30`", OUTPUT / "exclusive", str(feed), version, ("request.Days <= 30\n  return", "request.Days < 30\n  return"))
    tool = new.folder / "tool/trulic"

    print(f"# The same application with Trulic {old.version} and {new.version}\n")
    sdk = subprocess.run(["dotnet", "--version"], text=True, stdout=subprocess.PIPE, check=True).stdout.strip()
    print(f"SDK {sdk} on {platform.system()} {platform.machine()}. Each build has its own package cache.\n")
    print("| Package | Version | SHA-256 |\n|---|---|---|")
    for build in (old, new):
        rid_packages = sorted(name for name in build.hashes if name.startswith("Trulic.Cli."))
        for name in (*PACKAGES, *rid_packages):
            print(f"| {name} | {build.version} | `{build.hashes.get(name, 'not installed')}` |")
    failures = [f"{build.title}: {problem}" for build in (old, again, new) for problem in build.problems]
    for build in (old, again):
        failures += [f"{build.title}: {name} is not the package that baseline.json pins" for name, pinned in baseline["sha256"].items()
                     if build.hashes.get(name) != pinned]

    print("\n## The upgrade\n")
    decisions(old, new)
    print("The rule and its evidence: " + ", ".join(f"[{build.title}]({(build.folder / GUIDE).relative_to(OUTPUT)}#{RULE})" for build in (old, new)) + "\n")
    for build in (old, new):
        failures += [f"{build.title}: day {case} gives {build.decisions.get(case, 'no decision')}, and the rule requires {expected}"
                     for case, expected in EXPECTED.items() if build.decisions.get(case) != expected]
    failures += filter(None, [evidence(old, new, tool)])

    print("## Control: identical packages\n")
    if decisions(old, again):
        failures.append("two builds with identical packages differ")
    failures += filter(None, [evidence(old, again, tool)])

    print("## Control: an exclusive limit\n")
    if decisions(new, exclusive) != ["30"]:
        failures.append("an exclusive limit must change day 30 alone")
    print("\n".join(exclusive.problems) + "\n")
    if tool.exists() and (len(exclusive.problems) != 1 or '"refund window" row 2' not in exclusive.problems[0]):
        failures.append("the example for day 30 alone must refuse an exclusive limit")

    if evidence(new, exclusive, tool) is None:
        failures.append("a failed verification must leave the evidence comparison unavailable")

    if baseline["version"] == "0.4.0" and version.startswith("0.5."):
        print("## Migration from 0.4 to 0.5\n")
        before = Build("Before migration", OUTPUT / "before", NUGET, baseline["version"], migration="before")
        after = Build("After migration", OUTPUT / "after", str(feed), version, migration="apply")
        for build, reference in ((before, old), (after, new)):
            failures += [f"{build.title}: {problem}" for problem in build.problems]
            if build.hashes != reference.hashes:
                failures.append(f"{build.title}: the packages differ from the upgrade check")
            if build.decisions != EXPECTED:
                failures.append(f"{build.title}: the host did not give each expected decision")
        decisions(before, after)
        failures += filter(None, [evidence(before, after, tool)])

    print("## Control: remove the example for day 29\n")
    fewer = Build("One fewer example", OUTPUT / "fewer", str(feed), version, ("    (Request { Days: 29 }) == true\n", ""))
    failures += fewer.problems
    if decisions(new, fewer) or fewer.decisions != EXPECTED:
        failures.append("a missing example must not change any decision")
    failures += filter(None, [evidence(new, fewer, tool, expect_loss=True)])

    print("## Result\n")
    print("\n".join(f"- {failure}" for failure in failures) if failures else "The candidate meets each expectation and keeps the evidence.")
    return 1 if failures else 0


EXPECTED = json.loads((HERE / "expected.json").read_text())
OUTPUT = Path(sys.argv[2]).resolve() if len(sys.argv) == 3 else sys.exit(__doc__)
report = io.StringIO()
try:
    with redirect_stdout(report):
        code = main()
finally:
    if OUTPUT.exists():
        (OUTPUT / "report.md").write_text(report.getvalue())
    print(report.getvalue(), end="")
sys.exit(code)
