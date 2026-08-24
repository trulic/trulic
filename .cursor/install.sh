#!/usr/bin/env bash
# Cloud Agent install: idempotent dependency refresh for the Trulic toolchain.
# The base image supplies Node.js, git and curl; the .NET SDK pinned in
# global.json is the one missing toolchain, so it is installed here and linked
# onto PATH (no shell-profile mutation).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1

dotnet_dir="/usr/lib/dotnet"
required="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' global.json | head -1)"

if ! "$dotnet_dir/dotnet" --list-sdks 2>/dev/null | grep -q "^${required} "; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  chmod +x /tmp/dotnet-install.sh
  sudo mkdir -p "$dotnet_dir"
  # --jsonfile pins the install to the exact SDK band in global.json.
  sudo /tmp/dotnet-install.sh --jsonfile global.json --install-dir "$dotnet_dir" --no-path
fi
sudo ln -sf "$dotnet_dir/dotnet" /usr/local/bin/dotnet

dotnet --version

dotnet restore src/Trulic.sln
dotnet build src/Trulic.sln --no-restore -c Release

npm --prefix vscode-extension ci
