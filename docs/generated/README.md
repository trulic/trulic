# Generated Documentation

> [Back to main README](../../README.md)

This directory contains the **living documentation** Trulic renders from its own
`.trulic` sources — the `examples/` and `stdlib/` trees, and the dogfooded
policy modules the toolchain itself runs on. It is **auto-generated** and
committed to the repo as a working demonstration of the docs pipeline — **do not
edit these files directly**.

## Layout

| Path | Source |
| :--- | :--- |
| [`examples/`](./examples/) | Rendered from repo `examples/*.trulic` |
| [`stdlib/`](./stdlib/) | Rendered from repo `stdlib/*.trulic` |
| [`toolchain/compiler/`](./toolchain/compiler/) | The compiler's dogfooded policy modules (`src/Trulic.Compiler/**/*.trulic`, ADR-0018): trulic.json severity rules, verification-obligation arithmetic, the scalar type ABI |
| [`toolchain/verification/`](./toolchain/verification/) | The verification runtime's policy (`src/Trulic.Verification/*.trulic`): export mapping, precedence, proof-refusal classification, exit codes, SMT sort classification |
| [`toolchain/cli/`](./toolchain/cli/) | The CLI's command-surface policy (`src/Trulic.Cli/*.trulic`): `--logger` validation, proof-status labels |
| [`toolchain/lsp/`](./toolchain/lsp/) | The language server's rendering policy (`src/Trulic.Lsp/*.trulic`): completion and outline kinds |

The `toolchain/` pages are the rules the toolchain actually executes —
each verify row shown there ran, and its badge is the real outcome. If a
policy changes, these pages change in the same commit (enforced by the
docs-drift CI job).

Each directory contains:

- One `.md` file per module (human-readable)
- A single `docs.json` containing every module in that source tree (machine-readable)
- `.mmd` files for any shapes or entities with state transitions (Mermaid diagrams)

## Regenerating

From the repo root:

```bash
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- \
  compile docs --input ./examples --output ./docs/generated/examples \
  --deterministic --include-mermaid

dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- \
  compile docs --input ./stdlib --output ./docs/generated/stdlib \
  --deterministic --include-mermaid

# toolchain policy modules, one run per project:
#   src/Trulic.Compiler     → docs/generated/toolchain/compiler
#   src/Trulic.Verification → docs/generated/toolchain/verification
#   src/Trulic.Cli          → docs/generated/toolchain/cli
#   src/Trulic.Lsp          → docs/generated/toolchain/lsp
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- \
  compile docs --input ./src/Trulic.Verification --output ./docs/generated/toolchain/verification \
  --deterministic --include-mermaid
```

`--deterministic` omits the `generatedAt` timestamp from `docs.json` so
rerunning the command produces byte-identical output unless a source file
actually changed. `--include-mermaid` additionally emits standalone `.mmd`
state diagrams (Mermaid fenced blocks are always embedded in the `.md`
output regardless).

If you change a `.trulic` source file under `examples/`, `stdlib/`, or `src/`,
rerun the matching command above and commit the diff so the rendered docs stay
in lockstep with the source — the docs-drift CI job fails otherwise.
