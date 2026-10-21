---
status: accepted
date: 2026-08-14
---

# `List` encodes as a sequence sort; `take` and `drop` prove, the rest refuse

`SmtEncodingPolicy` gave every list a per-name uninterpreted sort, and its
rationale named the missing work: "sequence theory for lists". #729 adds five
collection members. The question was which of them a `proof` can discharge.

## Decision

`List` encodes as a Z3 sequence sort. `.take(n)` and `.drop(n)` discharge
through `seq.extract`. `.reverse`, `.keys`, `.values`, `.toLower` and
`.toUpper` refuse. Each refusal must carry a test that asserts `Refused` and
not `Verified`, so the boundary is committed rather than incidental.

## Why the other five refuse

Z3's sequence theory has no reverse primitive. A recursive definition over an
unbounded sequence is the only route, and it commonly returns `unknown`.

A `Map` stays on the uninterpreted family — an opaque value with no structure —
so no term yields the finite key list that `keys` and `values` must produce.
Encoding it as a Z3 array, the obvious widening, would not change that: arrays
are total functions with no enumerable domain.

`String` is an uninterpreted sort. Even with string theory, no case-mapping
axioms exist, so `toLower` can only be an uninterpreted function. Then
`toLower(a) == toLower(b)` holds only when `a == b`, which refuses precisely
the case-insensitive merge #729 exists to express. The encoding would be
correct in form and worthless in substance.

## Why refusing beats encoding badly

`SolverUnknown.Classify` maps Z3's `unknown` onto **unverified**, and
`trulic compile` exits non-zero on unverified. A refusal is warning-level.

So an encoding the solver cannot decide turns a yellow signal into a red build,
on a correct program. A stated decline is the safer of the two, and it is the
"Refuse Rather Than Pretend" principle applied to the encoder's own reach.

This is the trap for a future reader. `reverse` looks like an oversight beside
`take`. Encoding it "for completeness" breaks builds.

## Consequences

- The sort change is owner-level. It can flip any existing list-typed proof in
  either direction, so it must carry a differential test surface.
- Widening the boundary later is a design act with its own ADR, not a repair.
