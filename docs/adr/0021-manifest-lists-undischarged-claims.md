---
status: accepted
date: 2026-08-13
---

# The verification manifest lists undischarged claims

`__TrulicVerificationManifest` emits `VerifyEntries` and nothing else. A
consumer that reads the manifest can therefore see every `verify` row, and has
no way to know that `proof` and `conjecture` claims exist at all.

That is safe while the only consumers are the CLI and the LSP, because both
compile the `.trulic` sources and discharge every tier. It stops being safe
when a consumer reads the manifest alone. Such a consumer shows a green result
that silently omits a whole verification tier. A test surface that hides the
proof tier is worse than no test surface.

## Decision

The manifest gains a second public static field beside `VerifyEntries`:

```csharp
public static readonly IReadOnlyList<ClaimDescriptor> ClaimDescriptors
```

`ClaimDescriptor(Name, SourceFile, Line, Column, Block, Kind, TargetFunction)`
is a new record in `Trulic.Runtime.Verification`. `Kind` reuses the `ClaimKind`
vocabulary that `VerificationPolicy.trulic` already declares. A descriptor
carries no `Run` delegate — it describes a claim that the manifest alone cannot
discharge.

**Scope: `proof` and `conjecture` only.** Whole-module VCs are synthesized at
discharge time and carry no source span, so they cannot become a navigable row.
They stay with `compile verify`.

The field is **additive**. `VerifyEntries` keeps its shape, and
`ManifestLoader` tolerates the new field's absence, so an assembly built by an
older generator still yields its verify rows.

This revisits the 2026-05-27 grilling recorded at `ManifestLoader.cs:16-19`,
which chose discovery by known type name and treats the manifest's static-class
shape as a versioned ABI. That decision stands. This ADR widens the ABI
deliberately rather than working around it.

## Considered options

- **State the boundary in documentation only.** Rejected. A reader of the
  documentation is not the person looking at a green result.
- **Emit one unconditional row per assembly saying the proof tier did not
  run.** Rejected. It is permanent noise in a project that declares no proofs.

## Consequences

- A manifest consumer reports each descriptor as an explicit skipped row that
  names `trulic compile verify`. This applies the "Refuse Rather Than Pretend"
  principle to discovery: a claim the consumer cannot discharge appears as a
  stated refusal, never as an absence.
- The source generator, the doc emitters, and
  `docs/spec/doc-artifact.schema.json` all learn the new descriptor.
- The aggregate analyzers stay out of scope. `TRULIC3005` aggregates across
  sibling rows at run time inside `TraceCoverageChecker`, which depends on
  `Trulic.Compiler`. The verification obligation is a build-time analyzer, so
  the adopter's `dotnet build` already enforces it.
