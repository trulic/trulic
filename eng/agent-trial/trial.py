"""Prepare clean projects or check submitted source with an independent C# caller."""

import argparse
import json
import re
import shutil
import subprocess
import tempfile
from pathlib import Path
from xml.sax.saxutils import quoteattr

from probes import caller
from tasks import tasks, host


def run(folder, *args):
    return subprocess.run(["dotnet", *args], cwd=folder, text=True, check=True,
                          stdout=subprocess.PIPE).stdout


def prepare(folder, feed, version, instructions):
    folder.mkdir()
    (folder / "nuget.config").write_text(f"""<configuration>
  <packageSources><clear /><add key="local" value={quoteattr(str(feed.resolve()))} /></packageSources>
</configuration>
""")
    manifest = folder / ".config/dotnet-tools.json"
    manifest.parent.mkdir()
    manifest.write_text(json.dumps({"version": 1, "isRoot": True, "tools": {
        "trulic.cli": {"version": version, "commands": ["trulic"]}}}, indent=2))
    run(folder, "tool", "restore")
    if run(folder, "trulic", "--version").strip() != version:
        raise RuntimeError("Unexpected CLI version")
    (folder / "trulic.json").write_text('{ "layout": "in-host" }\n')
    (folder / "Shop.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Trulic.SourceGenerator" Version="[{version}]" />
  </ItemGroup>
</Project>
""")
    run(folder, "restore")
    shutil.rmtree(folder / "obj")
    if instructions:
        preview = run(folder, "trulic", "instructions")
        token = re.search(r"--apply ([A-F0-9]+)", preview)[1]
        run(folder, "trulic", "instructions", "--apply", token)
        if not (folder / "AGENTS.md").read_text():
            raise RuntimeError("Missing instructions")


def setup(root, feed, version, instructions=False):
    root.mkdir()
    with tempfile.TemporaryDirectory() as temp:
        template = Path(temp) / "template"
        prepare(template, feed, version, instructions)
        for task, (request, source) in tasks.items():
            project = root / task
            shutil.copytree(template, project)
            (project / "Rule.trulic").write_text(source)
            (project / "TASK.md").write_text(request + "\n")
            if task == "host":
                (project / "Checkout.cs").write_text(host)


def check(project, task):
    with tempfile.TemporaryDirectory() as temp:
        folder = Path(temp)
        for name in ("nuget.config", "trulic.json", "Shop.csproj"):
            shutil.copyfile(project / name, folder / name)
        for source in project.glob("*.trulic"):
            if source.is_file():
                shutil.copyfile(source, folder / source.name)
        if task == "host":
            shutil.copyfile(project / "Checkout.cs", folder / "Checkout.cs")
        (folder / "Program.cs").write_text(caller(task))
        csproj = folder / "Shop.csproj"
        csproj.write_text(csproj.read_text().replace("<PropertyGroup>", "<PropertyGroup><OutputType>Exe</OutputType>"))
        subprocess.run(["dotnet", "build", "--nologo", "-v:q"], cwd=folder, check=True)
        result = subprocess.run(["dotnet", "bin/Debug/net11.0/Shop.dll"], cwd=folder, text=True, stdout=subprocess.PIPE)
        print(result.stdout, end="")
        result.check_returncode()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--feed", type=Path)
    parser.add_argument("--version")
    parser.add_argument("--instructions", action="store_true")
    parser.add_argument("--check", choices=tasks)
    args = parser.parse_args()
    if args.check == "conflict":
        parser.error("Review the question and diff by hand.")
    if args.check:
        check(args.folder / args.check, args.check)
    elif args.feed and args.version:
        setup(args.folder, args.feed, args.version, args.instructions)
    else:
        parser.error("Give --feed and --version to prepare the projects.")
