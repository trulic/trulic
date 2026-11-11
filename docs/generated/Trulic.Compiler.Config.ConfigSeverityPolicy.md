# Module: Trulic.Compiler.Config.ConfigSeverityPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Single source of truth for the trulic.json diagnostic-severity rules:
> which severity tokens are recognized, how an override renders as a
> diagnostic severity, which diagnostic codes may be overridden at all
> (band 1 syntax and band 2 semantic codes are locked, with documented
> exceptions), and what applying an override does to a diagnostic. The
> loader calls the functions generated from this module — compiled into
> Trulic.Compiler itself through the checked-in bootstrap snapshot
> (ADR-0018), the first Trulic inside the compiler.

## Unions

### `ConfigSeverity`

A recognized trulic.json severity override value.

- **`Error`**
- **`Warning`**
- **`Info`**
- **`Suppressed`**

### `SeverityParse`

Result of parsing a trulic.json severity token (already lowercased at
the boundary).

- **`Recognized`(Value: ConfigSeverity)**
- **`Unrecognized`**

### `RenderedSeverity`

Severity vocabulary a rendered diagnostic can carry.

- **`Error`**
- **`Warning`**
- **`Info`**

### `OverrideEffect`

What applying an override does to a diagnostic: Suppressed drops it,
anything else adjusts its severity.

- **`Dropped`**
- **`Adjusted`(Severity: RenderedSeverity)**

## Functions

### `pure ParseSeverityToken(token: String): SeverityParse`

Parse a lowercased trulic.json severity token.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Recognized tokens** _[verified]_
  - `"error"` == SeverityParse.Recognized(ConfigSeverity.Error)
  - `"warning"` == SeverityParse.Recognized(ConfigSeverity.Warning)
  - `"info"` == SeverityParse.Recognized(ConfigSeverity.Info)
  - `"none"` == SeverityParse.Recognized(ConfigSeverity.Suppressed)
  - `"silent"` == SeverityParse.Unrecognized

### `pure RenderSeverity(o: ConfigSeverity): RenderedSeverity`

How an override value renders as a diagnostic severity. Suppressed
never renders — its diagnostics are dropped before rendering — so it
maps to the weakest severity to keep the function total.

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Severity rendering** _[verified]_
  - `ConfigSeverity.Error` == RenderedSeverity.Error
  - `ConfigSeverity.Warning` == RenderedSeverity.Warning
  - `ConfigSeverity.Info` == RenderedSeverity.Info
  - `ConfigSeverity.Suppressed` == RenderedSeverity.Info

### `pure ApplyOverride(o: ConfigSeverity): OverrideEffect`

What applying a configured override does to a diagnostic.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **Override effect** _[verified]_
  - `ConfigSeverity.Suppressed` == OverrideEffect.Dropped
  - `ConfigSeverity.Error` == OverrideEffect.Adjusted(RenderedSeverity.Error)
  - `ConfigSeverity.Warning` == OverrideEffect.Adjusted(RenderedSeverity.Warning)
  - `ConfigSeverity.Info` == OverrideEffect.Adjusted(RenderedSeverity.Info)

### `pure IsOverridable(band: Integer, code: String): Boolean`

Whether a diagnostic code accepts a trulic.json severity override.
Band 1 (syntax) and band 2 (semantic) codes are locked — a program
either parses and typechecks or it doesn't. Four band-2 codes are
deliberately overridable: TRULIC2051 (the examples-tier import
boundary, #277) is a structural boundary an adopter may downgrade,
TRULIC2030 (predicate-match exhaustiveness, #396) is an advisory warning
over an undecidable domain that strict teams may escalate to an error,
TRULIC2086 (redundant duplicate-variant match arm, #377) is a
reachability warning strict teams may escalate, and TRULIC2102
(value-match exhaustiveness, #599) is the literal-arm half of TRULIC2030
and carries the same advisory shape: the catch-all it asks for may be
dead code under a narrowing the language cannot express. Five band-3
codes are locked: TRULIC3011 (the ADR-0005 purity gate) is a soundness
floor; TRULIC3002 (Contract Rejection Obligations, #859) is a build
gate the language reference states unconditionally — an obligation a
project config can switch off is a report, not a gate; TRULIC3020 (an
unproven alias landing, #751) is the gate that keeps a landing from
throwing at run time, so lowering it brings the throw back; and
TRULIC3021 (a proven landing that threw) and TRULIC3024 (a forall claim
whose run contradicts Z3, #1049) report a wrong proof. Three
codes mean the program could not be built or run, so nothing is
verified once one stands, and lowering it would pass a build that ran
nothing (#1276): TRULIC0001 (the generated C# does not compile),
TRULIC3012 (an extern's implementation file is missing) and TRULIC3004
(a rejection outside the declared set, which emits C# that does not
compile).

**Evidence:** 15 outcomes · 15 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 15

**Mutation:** 15 variants · 15 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Override bands** _[verified]_
  - `(1, "TRULIC1001")` == false
  - `(2, "TRULIC2030")` == true
  - `(2, "TRULIC2051")` == true
  - `(2, "TRULIC2086")` == true
  - `(2, "TRULIC2102")` == true
  - `(2, "TRULIC2038")` == false
  - `(2, "TRULIC2101")` == false
  - `(2, "TRULIC2107")` == false
  - `(2, "TRULIC2108")` == false
  - `(2, "TRULIC2114")` == false
  - `(2, "TRULIC2115")` == false
  - `(2, "TRULIC2116")` == false
  - `(2, "TRULIC2117")` == false
  - `(2, "TRULIC2118")` == false
  - `(2, "TRULIC2119")` == false
  - `(2, "TRULIC2120")` == false
  - `(2, "TRULIC2121")` == false
  - `(2, "TRULIC2122")` == false
  - `(3, "TRULIC3002")` == false
  - `(3, "TRULIC3011")` == false
  - `(3, "TRULIC3020")` == false
  - `(3, "TRULIC3021")` == false
  - `(3, "TRULIC3024")` == false
  - `(0, "TRULIC0001")` == false
  - `(3, "TRULIC3004")` == false
  - `(3, "TRULIC3012")` == false
  - `(3, "TRULIC3001")` == true
  - `(3, "TRULIC3019")` == true
  - `(3, "TRULIC3005")` == true
  - `(3, "TRULIC3018")` == true
  - `(3, "TRULIC3025")` == true
  - `(6, "TRULIC6006")` == true
  - `(9, "TRULIC9001")` == true

## Module evidence

**Evidence:** 25 outcomes · 25 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 25

**Mutation:** 22 variants · 22 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 25 outcomes · 25 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 25; mutation: 22 variants · 22 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

