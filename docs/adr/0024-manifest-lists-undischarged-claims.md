---
status: accepted
date: 2026-08-13
amended: 2026-10-21
---

# The verification manifest lists undischarged claims

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). Claim badges follow
> [the language reference §6.9](../language-reference.md#69-universal-claims-verify--forall). Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. The manifest lists one claim kind, `ClaimKind.Forall`, in place of
> `Proof` and `Conjecture`; the **Scope** section reads `verify … forall` claims
> only.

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
is a new record in `Trulic.Runtime.Internal.Verification`. `Kind` reuses the `ClaimKind`
vocabulary that `VerificationPolicy.trulic` already declares. A descriptor
carries no `Run` delegate — it describes a claim that the manifest alone cannot
discharge.

**Scope: `proof` and `conjecture` only.** Whole-module VCs are synthesized at
discharge time and carry no source span, so they cannot become a navigable row.
They stay with `trulic compile`.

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
  names `trulic compile`. This applies the "Refuse Rather Than Pretend"
  principle to discovery: a claim the consumer cannot discharge appears as a
  stated refusal, never as an absence.
- The source generator learns the new descriptor. The doc emitters and
  `docs/spec/doc-artifact.schema.json` do **not**: they already describe
  `proof` and `conjecture` blocks from source, and the doc artifact describes
  Trulic source rather than the emitted C# ABI. It does not describe
  `VerifyEntries` either, so `ClaimDescriptors` does not belong there.
- A module whose only obligations are claims now emits a manifest. The
  emission gate asked whether a module had verify rows, so a claim-only module
  emitted no manifest at all — this ADR's failure mode in its strongest form.
- One convention names a claim, and it is not the one that names a verify row:
  a claim maps every non-alphanumeric character to `_`, a verify row drops
  punctuation. The descriptor's `Name` must equal what the verifier reports, so
  the convention has a single owner and the two sanitisers are pinned apart.
- The aggregate analyzers stay out of scope. `TRULIC3005` aggregates across
  sibling rows at run time inside `OutcomeObligationRule` (once
  `TraceCoverageChecker`, retired by #302), which depends on
  `Trulic.Compiler`. The verification obligation is a build-time analyzer, so
  the adopter's `dotnet build` already enforces it.
