---
status: accepted
date: 2026-07-15
---

# Module identity is the dotted name; `namespace` leaves the language; names may derive from folders

A module's identity was already its `Name` alone (TRULIC2060 rejects any two
modules sharing one), but three tensions remained (#493): the `namespace`
clause read like a C#-style disambiguator while being emit-only; deep dotted
names duplicated what folder structure already said; and the config-set
`namespace_prefix` sat one misreading away from becoming part of identity.

## Decision

**1. Identity is the full dotted module name — nothing else.** The dotted name
*is* the namespace system of the domain world. The emit namespace never
participates in identity; TRULIC2060 as shipped is correct. Cross-package
collisions (future package ecosystem, #66) are answered by vendor prefixes,
mechanically supported below.

**2. The `namespace` clause is removed from the language.** The emit namespace
is configured only via `trulic.json` (`namespace_prefix`) — a host-binding
rendering concern with a single home, no longer a language construct that
invites the C# mental model. (Moots #400; removes one of #505's corruption
triggers.)

**3. Opt-in folder-derived names** via a `trulic.json` setting:

```json
"module_names": { "mode": "folders", "root": "src/domain", "prefix": "Acme" }
```

- **Compositional FQN, always:** `prefix` + folder segments (relative to
  `root`) + declared name. `billing/orders.trulic` declaring `module Orders`
  is `Acme.billing.Orders`. Dotted leaves are allowed (`module pricing.Discounts`
  in `billing/` → `…billing.pricing.Discounts`); `extern module`s follow the
  identical rule; there is no absolute-name escape hatch. A file outside
  `root` is a hard error. Default mode is `declared` (today's behavior); a
  flat root with fully-dotted declarations behaves identically in both modes.
- **Convention-free segments:** folder names are taken verbatim; the only
  mapping is `-` → `_`. No case normalization — casing conventions belong to
  emitters, not identity (the C# emitter PascalCases segments when forming
  namespaces; a future Go/Rust/WASM backend maps to its own conventions).
  Unmappable segments are hard errors.
- **Portable collision refusal:** sibling folders whose names differ only by
  case or separators are rejected on every OS, so case-insensitive
  filesystems cannot silently merge what case-sensitive ones distinguish.
  Identity comparison itself stays exact.
- **Declaration is truth; filename is advisory.** The `module` declaration
  supplies the leaf; a filename/leaf mismatch is a 6xxx lint with a quick-fix,
  not an error.
- **Move = rename.** Moving a file across folders renames the module: the LSP
  file-move hook runs the rename refactor (imports, qualified references,
  `fulfills`) before the move commits; an out-of-editor move surfaces as an
  unresolved import with a targeted hint ("module `billing.Orders` not found —
  did it move to `shipping.Orders`?", matched on leaf + declaration shape)
  and a quick-fix. Proof-cache entries roll over per declaration; doc-artifact
  identity and TRULIC2060 operate on the derived FQN with no special cases.

## The config-independence principle, scoped

*Deployment* knobs (`namespace_prefix`) must never affect domain identity —
the same source must mean the same domain regardless of where it deploys.
`module_names` is a *source-organization* mode: fixed per project, versioned
with the source, making identity a pure function of (declared mode × source
tree). It is an argued exception, not an erosion.

## Consequences

- Breaking: existing `namespace` clauses move to `trulic.json`; ships before
  first public release.
- Style uniformity across the ecosystem is deliberately not enforced
  (verbatim segments admit lowercase and PascalCase worlds); a configurable
  style lint carries per-project consistency.
- The repo's own layout becomes the showcase: `examples/Core.trulic`
  declaring `module Examples.Core` reduces to `module Core` under folder mode.
