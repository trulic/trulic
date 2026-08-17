#!/bin/sh
set -e
export PATH="$PATH:/root/.dotnet"
regen() {
  dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj --no-build -c Release -- \
    compile docs --input "$1" --output "docs/generated/$2" --deterministic --include-mermaid
}
regen examples examples
regen stdlib stdlib
regen src/Trulic.Compiler toolchain/compiler
regen src/Trulic.Verification toolchain/verification
regen src/Trulic.Verification.Execution toolchain/verification-execution
regen src/Trulic.Cli toolchain/cli
regen src/Trulic.Lsp toolchain/lsp
