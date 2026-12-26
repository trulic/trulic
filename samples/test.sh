#!/usr/bin/env bash
# Runs each sample against Trulic packages built from this checkout. Pass --no-build to pack the last build.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd -P)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

for project in Trulic.Runtime Trulic.SourceGenerator; do
  dotnet pack "$root/src/$project/$project.csproj" -c Release -o "$work/feed" "$@"
done
package=$(basename "$work"/feed/Trulic.Runtime.*.nupkg .nupkg)
export TrulicVersion=${package#Trulic.Runtime.}

# Two builds of one commit have the same version, so the shared package folder can hold an older one.
export NUGET_PACKAGES="$work/packages"
export RestoreConfigFile="$work/nuget.config"
cat > "$RestoreConfigFile" <<CONFIG
<configuration>
  <packageSources>
    <clear />
    <add key="checkout" value="$work/feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="checkout"><package pattern="Trulic.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

for domain in "$root"/samples/*/*/trulic.json; do
  (cd "$(dirname "$domain")" && dotnet run --project "$root/src/Trulic.Cli" -c Release "$@" -- compile)
done
for tests in "$root"/samples/*/*.Tests/; do
  dotnet test "$tests" -c Release
done
