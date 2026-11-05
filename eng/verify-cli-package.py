"""Check the CLI's build, publish and tool-package runtime closure."""

import argparse
import hashlib
import json
from pathlib import Path
import zipfile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def verify(build, published, packages):
    dependencies = json.loads((build / "trulic.deps.json").read_text(encoding="utf-8"))
    spectre = {k: v for k, v in dependencies["libraries"].items()
               if k.startswith("Spectre.Console.Cli/")}
    assert len(spectre) == 1, spectre
    assert next(iter(spectre.values()))["type"] == "project", spectre
    target = dependencies["targets"][dependencies["runtimeTarget"]["name"]]
    runtime = sorted(Path(name).name for library in target.values()
                     for name in library.get("runtime", {}))
    assert runtime and all(name.endswith(".dll") for name in runtime), runtime
    assert len(runtime) == len(set(runtime)), "Duplicate runtime assembly names"
    assert "Spectre.Console.Cli.dll" in runtime
    assert "NJsonSchema.dll" in runtime, "OpenCLI's runtime dependency is absent"
    rid_assets = []
    for library in target.values():
        for name, metadata in library.get("runtimeTargets", {}).items():
            assert metadata["assetType"] in ("native", "runtime"), (name, metadata)
            rid_assets.append(name)
    native_names = {Path(name).name for library in target.values()
                    for name, metadata in library.get("runtimeTargets", {}).items()
                    if metadata["assetType"] == "native"}
    root_native = sorted(name for name in native_names if (build / name).is_file())
    notices = ["THIRD-PARTY-NOTICES.md", "ThirdParty/Spectre.Console.Cli/LICENSE.md",
               "ThirdParty/Spectre.Console.Cli/OpenCLI-LICENSE.md"]
    names = runtime + rid_assets + root_native + ["Spectre.Console.Cli.pdb"] + notices
    package_files = list(packages.glob("Trulic.Cli.*.nupkg"))
    assert len(package_files) == 1, package_files
    with zipfile.ZipFile(package_files[0]) as package:
        dll_entries = [n for n in package.namelist() if n.endswith("/Spectre.Console.Cli.dll")]
        assert len(dll_entries) == 1, dll_entries
        prefix = dll_entries[0].removesuffix("Spectre.Console.Cli.dll")
        packaged = sorted(n[len(prefix):] for n in package.namelist()
                          if n.startswith(prefix) and "/" not in n[len(prefix):] and n.endswith(".dll"))
        root_dlls = sorted(runtime + [n for n in root_native if n.endswith(".dll")])
        assert packaged == root_dlls, ("package runtime population", packaged, root_dlls)
        assert sorted(p.name for p in published.glob("*.dll")) == root_dlls, "Publish runtime population differs"
        for name in names:
            expected = digest((build / name).read_bytes())
            assert digest((published / name).read_bytes()) == expected, ("publish", name)
            assert digest(package.read(prefix + name)) == expected, ("package", name)
    return {"runtimeAssemblies": len(runtime), "matchedFiles": len(names), "package": package_files[0].name}


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--build", required=True, type=Path)
    parser.add_argument("--publish", required=True, type=Path)
    parser.add_argument("--packages", required=True, type=Path)
    arguments = parser.parse_args()
    print(json.dumps(verify(arguments.build, arguments.publish, arguments.packages)))
