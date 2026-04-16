# Doc-Artifact Schema Changelog

Changes to the JSON artifact shape emitted by `trulic compile docs`. The
shape is locked to `docs/spec/doc-artifact.schema.json` for each version.
Downstream tooling can rely on the schema for a given version; anything
not listed in the schema is not part of the stable contract.

When the shape changes:

1. Bump the top-level `version` string in
   `src/Trulic.Compiler/CodeGen/DocumentationJsonEmitter.cs`.
2. Update `docs/spec/doc-artifact.schema.json` to describe the new shape.
3. Add an entry below describing what changed and why.
4. Regenerate `docs/generated/` so the committed samples round-trip under
   the new schema.

## 0.5 — 2026-04 (current)

Adds cross-module navigation metadata so renderers can build a linked
site without re-parsing source.

- New top-level `referenceIndex[]` — one entry per cross-module type
  reference with fields `module`, `name`, and `referencedBy[]`.
  Deterministically ordered by `(module, name)`. Scope: cross-module
  **type** references only; function-call references would require full
  name resolution to distinguish a module prefix from a union-variant
  accessor (`OrderStatus.Draft`) and are deliberately deferred.
- New per-module `imports[]` array — each entry carries `module`, an
  optional `alias` (emitted only when the import explicitly declared
  one), and an optional `symbols[]` list (emitted only for selective
  imports like `import Foo.Bar { A, B }`).
- Both new arrays are always emitted; empty arrays stand in for "no
  cross-module references" / "no imports" so consumers can iterate
  unconditionally.

## 0.4 — 2026-04

First locked version. Covers every construct emitted by the current
compiler. Top-level shape:

```
{
  "version": "0.4",
  "generatedAt"?: <iso-timestamp>,
  "modules": [
    {
      "name": <module-name>,
      "rationale"?: <raw-text>,
      "tags": [...],
      "types": [...],
      "traits": [...],
      "unions": [...],
      "errors": [...],
      "shapes": [...],
      "entities": [...],
      "functions": [...],
      "projections": [...]
    }
  ]
}
```

Highlights:

- `rationale` is the raw body of a `rationale { ... }` block with CRLF /
  CR normalized to LF and a common-prefix dedent applied.
- Type / shape / entity `checks[]` entries carry `condition`, `rejects`,
  and optional `because` rationale text.
- Shape/entity `transitionGraph.transitions[]` entries carry per-arrow
  `checks[]` (with `because`) and `fulfills[]` references.
- Function `verifications[].assertions[]` entries carry full content: an
  `inputs` list plus an `expected` object with a primary `kind`
  (`equality` / `pattern` / `rejects` / `unknown`) and optional
  `emits` / `taggedWith` sidecars for compound forms.
- `projections[]` entries carry an `init[]` array of field assignments
  and a `handlers[]` table with event / binding / body-size.
- `generatedAt` is omitted when the CLI is invoked with
  `--deterministic` so committed artifacts round-trip byte-identically.
