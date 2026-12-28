#!/usr/bin/env bash
# Runs each sample against Trulic packages built from this checkout. It needs Docker for the databases.
# With a folder of packages as argument, it uses those and the last Release build of the CLI.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd -P)
work=$(mktemp -d)
databases=("$root"/samples/*/compose.yaml)
compose() { for file in "${databases[@]}"; do docker compose -f "$file" "$@"; done; }
trap 'compose down; rm -rf "$work"' EXIT

if [[ $# -gt 0 ]]; then
  feed=$(cd "$1" && pwd -P)
else
  feed="$work/feed"
  dotnet build "$root/src/Trulic.Cli/Trulic.Cli.csproj" -c Release
  for project in Trulic.Runtime Trulic.SourceGenerator Trulic.AspNetCore Trulic.HostTesting Trulic.Verification.Execution Trulic.Testing; do
    dotnet pack "$root/src/$project/$project.csproj" -c Release -o "$feed"
  done
fi
package=$(basename "$feed"/Trulic.Runtime.*.nupkg .nupkg)
export TrulicVersion=${package#Trulic.Runtime.}

# Two builds of one commit have the same version, so the shared package folder can hold an older one.
export NUGET_PACKAGES="$work/packages"
# The restore output of a build points at that folder. `dotnet test` reads it before it restores, and finds no tests
# when the folder is gone.
export ArtifactsPath="$work/build"
export RestoreConfigFile="$work/nuget.config"
cat > "$RestoreConfigFile" <<CONFIG
<configuration>
  <packageSources>
    <clear />
    <add key="checkout" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="checkout"><package pattern="Trulic.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

for domain in "$root"/samples/*/*/trulic.json; do
  (cd "$(dirname "$domain")" && dotnet "$root/src/Trulic.Cli/bin/Release/net11.0/trulic.dll" compile)
done
compose up -d --wait
# A sample can have a `global.json`, so each run starts in its folder.
for tests in "$root"/samples/*/*.Tests/; do
  (cd "$tests" && dotnet test -c Release)
done
# The verify rows of the rules are a part of the Debug build only.
for rows in "$root"/samples/*/*.Verify/; do
  (cd "$rows" && dotnet test -c Debug)
done
