---
status: accepted
date: 2026-07-15
---

# The stdlib boundary: core ships what users cannot author; domain patterns are templates

`Standard.Money` was defined three incompatible ways across reference, examples,
and stdlib (#388), missing operations (#395, #434), and forced a single answer
to questions that legitimately differ by domain (is money signed?). The deeper
question: why does a *domain* concept live in the toolchain at all?

## Decision

**The stdlib contains only what an adopter cannot author: extern modules.**
`Standard.Security` and `Standard.Encoding` stay — their bodies are bundled,
purity-gated C# that users cannot write by definition, and cryptographic
implementations need one centrally patched home (a CVE fix must not require a
thousand adopters to fix a thousand copies). `Option`/`Result`/`List`/`Map`
are runtime types the language itself depends on, not stdlib.

**Pure-Trulic domain modules are distributed as maintained templates, not
stdlib.** `Standard.Money` becomes the first entry of a pattern library:
a copyable `.trulic` file scaffolded via `trulic init --pattern money`, owned
by the adopter from the moment of copy. Trulic makes this safe where other
languages cannot: **the verification travels with the source** — the copied
file carries its `check`s, verify rows, and proofs, and the adopter's own
build discharges them forever. Copying is a supported distribution mode, not
drift risk.

The Money template itself ships reconciled and completed: one canonical
definition, **signed** amounts (refunds and ledger deltas are negative money;
the dead `NegativeAmount` error is deleted), guarded comparisons rejecting
`CurrencyMismatch` like `Add`/`Subtract` do, and **`Allocate`**
(largest-remainder distribution at the currency's minor unit, deterministic,
with a `proof` that the parts sum to the whole). Scalar `Divide` is
deliberately absent: dividing money is almost always allocation, and scalar
division needs an explicit settlement and remainder policy. Exact Rational division itself is defined by [ADR-0044](0044-exact-rational-arithmetic.md).
Decision points (signedness, remainder rule) are marked as comments in the
template — each domain edits its own copy.

## Why not keep Money in stdlib

- A stdlib type must impose one invariant set; money's invariants are
  domain-specific. The template documents the choice instead of making it.
- Stdlib evolution is coupled to toolchain releases; a template is adapted
  without upgrading Trulic.
- Template distribution needs no package infrastructure — it works before
  #66 (package manager) exists.

## Revisit trigger

When #66 lands and separately-compiled packages need to *exchange* domain
values, a shared type becomes valuable. The answer then is a versioned,
opt-in **package**, still not core.

## Consequences

- `Standard.Money` leaves the public stdlib surface (its `.public.txt` ABI
  pin is retired — one fewer 0.x compatibility guarantee).
- The sample app (#273) adopts Money via the template workflow, demonstrating
  the intended path.
- The stdlib hardening work (#436: PBKDF2 floors) is unaffected.
