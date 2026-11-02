---
status: accepted
date: 2026-05-31
amended: 2026-10-22
---

# Externs are host-implemented, not host-callable — and verified pure

> **Amendment 2026-10-22 (#922, #1046).** The purity gate checks *how* an
> implementation computes, and verify vectors check *what* it returns on the
> inputs they name. Neither states what the domain relies on for every other
> input. An extern now records that in a `because "…"` clause after its
> signature. A `public extern` without one warns `TRULIC3019`, and every stdlib
> extern has one. The text is documentation of trust, not logic: it reaches the
> doc artifact (`because`, schema 0.24), the trust report of every module that
> reaches the extern, the hover and the `TRULIC3013` message, and it moves no
> Logic Hash.

[ADR-0001](0001-extern-restricted-to-extern-modules.md) restricts `extern` to
dedicated extern modules and frames externs as *domain primitives*: conceptually
pure (deterministic, no side effects, no ambient input) but inexpressible in
Trulic source. It does not say **who** provides the body, how the body binds, or
what keeps the trusted-pure contract honest. This ADR locks those decisions.

## Decision

**The library that declares an extern ships its C# implementation.** Not the
host. Earlier framing had the host supply extern bodies; that makes the stdlib
unusable (every consumer would reimplement `Sha256`) and is incompatible with
the source-as-canonical distribution model. The declaring library bundles the
implementation in its own source tree; consumers `import` and call, and never
see or write extern bodies.

**Binding is a partial class declared via an `impl "…"` clause.** An
`extern module` names its host C# file(s) in source:

```trulic
extern module Standard.Security impl "Security.impl.cs"

public extern Sha256(data: Bytes): Bytes
```

The compiler emits the wrapper as `public static partial class
SecurityFunctions` with a partial-method *declaration* per extern (no body); the
library author writes the matching partial body:

```csharp
public static partial class SecurityFunctions
{
    public static partial TrulicBytes Sha256(TrulicBytes data) =>
        TrulicBytes.From(SHA256.HashData(data.AsSpan()));
}
```

An implementation takes and returns the VALUE type, never a `byte[]`
(ADR-0033). That is what closes the argument-mutation gap the purity gate does
not check: an implementation holds no writable view of its input.

The C# compiler enforces the match — an unimplemented partial is a compile
error, so a missing body cannot ship silently. The `impl` path is resolved
relative to the declaring `.trulic`; the verify pipeline compiles those files
into its in-memory compilation so verifies that touch an extern run against the
real implementation. A clause naming a missing file is `TRULIC3012`. The clause
is meaningful only on an extern module (`TRULIC2041` otherwise).

**Visibility is per-function, internal by default.** A bare `extern` maps to C#
`internal` (library-internal); `public extern` maps to `public` (host-callable).
Most library externs are implementation-detail helpers, so the unmarked common
case is internal; authors opt into host-facing API surface deliberately. The
host's only contact with an extern is *providing* its body, not *calling* it —
host code orchestrates the domain through ordinary Trulic functions, which
dispatch to externs internally.

**The trusted-pure contract is enforced, not assumed — the purity gate.** A
host C# body could call `File.ReadAllText`, `DateTime.Now`, `Console.WriteLine`,
or read mutable static state, silently poisoning every verified function that
transitively depends on it. The verify pipeline therefore purity-checks the
ingested impl trees and rejects impurity as `TRULIC3011`. The model is a
**symbol denylist within a closed assembly-allowlist**:

- A curated `BannedSymbols.txt` (BannedApiAnalyzers format), embedded in
  `Trulic.Verification` and versioned with the toolchain (extern authors cannot
  weaken it), bans the impure BCL surface: filesystem, network, console,
  ambient clock and locale, randomness, sync-over-async, reflection, interop. It
  is matched at **symbol** level for the two mixed namespaces —
  `System.Security.Cryptography` (the pure hashers stay usable; only the RNG
  types are banned) and `System.IO` (in-memory streams stay; only filesystem
  types are banned).
- A small non-symbol complement flags what a symbol denylist cannot express.
  It holds `unsafe`/pointer/`stackalloc`/`fixed`. It holds **mutable static
  fields**, which are static fields that are neither `const` nor `readonly`.
  It also holds the **zone promotion** of a zone-less value to an instant.
  The promotion takes the machine's offset. It is the only host-zone route a
  denylist entry cannot name. The compiler inserts one spelling. The other
  needs a bare `#ctor`, and that takes the legal two-argument form with it
  (#795, ADR-0029).
- The **closed reference set** the pipeline already imposes (`TPA +
  Trulic.Runtime`) means a call into any third-party assembly does not resolve
  at all — impurity cannot be laundered through a NuGet package, because the
  package is not referenceable.

`TRULIC3011` is a **soundness floor**: fixed `error` severity, **not**
overridable via `trulic.json` (#194) — a severity knob would be suppression by
another name, and under source-as-canonical it would ship to every consumer.
There is no in-source suppression. The designed escape for genuine impurity is a
**capability** (`Moment`, `Seed`, `CauseId`, per ADR-0001), not an extern.

**A record an extern returns is a host entry (#751).** The purity gate does not
ban C# `with`, which copies a shape or an entity without running its checks,
so a host body can return a record its checks refuse. The wrapper re-checks
every record the result holds, at any depth (a bare result, an `Option`'s
value, a `Result`'s success), inside its `try`, as a generated entry re-checks
the records it is handed. A failed check is the extern's
`ExternFault.Unexpected`, so a Trulic caller, and the Z3 tier that reads a
record as passing its checks, never sees the broken record.

## Boundaries

- **Library = compilation unit, for now.** `internal` enforcement leans on C#
  accessibility at the assembly boundary, which holds while one Trulic library
  compiles to one C# assembly. A Trulic-level cross-library import check waits
  for the package manager's per-package boundary (#66); until then the rule is
  vacuously true at the Trulic layer and C# accessibility has teeth at the host
  layer.
- **Third-party-backed externs are out of scope.** `Argon2id`, `BCrypt`,
  `MurmurHash3` need third-party NuGet dependencies; admitting blessed
  third-party assemblies into the verify reference set is deferred to the stdlib
  NuGet-dependency-policy follow-up. Until then they stay trimmed from stdlib.
- **SMT proof discharge is unchanged.** The encoder still cannot see through any
  C# body, pure or not, so proof discharge across an extern still refuses
  (#280). The purity gate only makes the *runtime-execution* verify path
  trustworthy; the two are complementary layers.

## Residual gaps (accepted for v1)

- Mutating the *contents* of a `static readonly` reference (e.g. a
  `static readonly byte[]` lookup table) is not flagged — escape/mutation
  analysis is disproportionate, and constant lookup tables (crypto S-boxes) are
  the common legitimate shape the `readonly` allowance exists to permit.
  Mutating an ARGUMENT is a separate gap, and it is closed by the type rather
  than by the gate (ADR-0033): a domain value grants no write.
- Third-party assembly trust is unreachable rather than verified — closed by the
  reference set today, it becomes a live concern only when the blessed-dependency
  path lands.

## Consequences

- Codegen emits extern modules as `partial` wrapper classes with partial-method
  declarations carrying per-function accessibility.
- The stdlib ships pure-BCL companion impls for its retained externs; the
  verify pipeline ingests and purity-checks them.
- The doc artifact surfaces `module.implPaths` and per-extern `visibility`
  (schema 0.7) so a contract's implementation binding and host-callability are
  documented even though the body is not host-invocable.
- `#306`'s `namespace_prefix` knob has no meaningful effect on internal
  externs, so any extern-specific carve-out there can be dropped.
