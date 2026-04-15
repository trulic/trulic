# Generated Documentation

> [Back to main README](../../README.md)

This directory contains the **living documentation** Trulic renders from its own
`examples/` and `stdlib/` `.trulic` files. It is **auto-generated** and
committed to the repo as a working demonstration of the docs pipeline — **do not
edit these files directly**.

## Layout

| Path | Source |
| :--- | :--- |
| [`examples/`](./examples/) | Rendered from repo `examples/*.trulic` |
| [`stdlib/`](./stdlib/) | Rendered from repo `stdlib/*.trulic` |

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
```

`--deterministic` omits the `generatedAt` timestamp from `docs.json` so
rerunning the command produces byte-identical output unless a source file
actually changed. `--include-mermaid` additionally emits standalone `.mmd`
state diagrams (Mermaid fenced blocks are always embedded in the `.md`
output regardless).

If you change a `.trulic` source file under `examples/` or `stdlib/`, rerun the
commands above and commit the diff so the rendered docs stay in lockstep with
the source. A future CI job will enforce this automatically (tracked in
[trulic/trulic#168](https://github.com/trulic/trulic/issues/168)).
