# Generated Documentation

> [Back to main README](../../README.md)

This directory holds the **living documentation** Trulic renders from its own
`.trulic` sources. Each subdirectory is the output of one `trulic compile docs`
run and carries its own generated `README.md` describing what is inside it —
this page only records which source tree each one comes from, and how to
regenerate it, because no single run can know that about its siblings (#922).

**Do not edit any file inside the seven directories below.** The next run
overwrites them. This page is the exception: no run writes it, because no
single run knows about its siblings, so it is maintained by hand.

## Layout

| Path | Rendered from |
| :--- | :--- |
| [`examples/`](./examples/) | `examples/*.trulic` |
| [`stdlib/`](./stdlib/) | `stdlib/*.trulic` |
| [`toolchain/compiler/`](./toolchain/compiler/) | `src/Trulic.Compiler/**/*.trulic` |
| [`toolchain/verification/`](./toolchain/verification/) | `src/Trulic.Verification/*.trulic` |
| [`toolchain/verification-execution/`](./toolchain/verification-execution/) | `src/Trulic.Verification.Execution/*.trulic` |
| [`toolchain/cli/`](./toolchain/cli/) | `src/Trulic.Cli/*.trulic` |
| [`toolchain/lsp/`](./toolchain/lsp/) | `src/Trulic.Lsp/*.trulic` |

The `toolchain/` pages are the rules the toolchain actually executes — each
verify row shown there ran, and its badge is the real outcome (ADR-0018). If a
policy changes, these pages change in the same commit, enforced by the
docs-drift CI job.

## Regenerating

From the repo root, one run per row above:

```bash
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- \
  compile docs --input ./examples --output ./docs/generated/examples \
  --deterministic --include-mermaid
```

Substitute the input and output from the table for the other six —
`./stdlib` → `./docs/generated/stdlib`, `./src/Trulic.Verification` →
`./docs/generated/toolchain/verification`, and so on.

`--deterministic` omits the `generatedAt` timestamp from `docs.json` so
rerunning produces byte-identical output unless a source file actually
changed. `--include-mermaid` additionally emits standalone `.mmd` state
diagrams; Mermaid fenced blocks are embedded in the `.md` output either way.

Change a `.trulic` file under `examples/`, `stdlib/`, or `src/`, and rerun the
matching command before committing — the docs-drift CI job fails otherwise.
