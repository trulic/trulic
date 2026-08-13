---
status: accepted
date: 2026-08-13
---

# `Bytes` compares by content, and the emitted type carries the rule

`Bytes` lowers to `byte[]`, whose host equality is REFERENCE identity. Every
emitted composite compared its members with the host's default comparer, so the
hole reached a shape field, an entity's identity field, a union variant's
payload, a constrained alias wrapper, and the runtime `List` / `Map` / `Option`
/ `Result`. §3.7.5 already promised one recursion rule with no exceptions.
`Bytes` was the exception, and it was silent.

The visible symptoms all looked local. A `rejects` row that supplied a payload
reported Verified against a payload the code cannot produce (#589). An `emits`
row over a `Bytes` event field failed a correct program. A verify `==` against
a shape carrying a `Bytes` failed a correct program. Four rounds of review on
#589 each fixed the comparison at ONE site and found the next defect on the
same seam, because each round answered a question the site should never have
been asking.

## Decision

**Value equality lives in the emitted type, not at the comparison site.**

Every emitted record — shape, entity, union variant, alias wrapper — emits its
own `Equals` and `GetHashCode`, and every member routes through
`Trulic.Runtime.TrulicEquality`, the single place that knows `Bytes` compares by
content. The runtime generics route through the same helper. Recursion is then
free: a composite member's own `Equals` arrives back at the helper, so a
`Bytes` nested under a list under a shape under a variant compares by content
without any caller knowing it is there.

A comparison site consequently compares whole values. The `rejects` seam needs
no field list, no alias terminal, and no declaring module, which is why the
four open defects closed together rather than one at a time — the questions
whose wrong answers produced them are no longer asked.

**Emitted for every record, not only for one carrying `Bytes`.** Deciding per
type requires a walk over generic arguments, alias chains and declaration
types, each resolved in its declaring module. That walk is exactly what the
four review rounds got wrong, and a wrong answer from it is silent. The uniform
version cannot be wrong, and it costs one regeneration of the golden corpus.

**Hashing moves with equality.** Content equality with a reference hash breaks
the contract, so a `Bytes` hashes its content. That is O(n) in the length,
every time such a value is hashed. The alternative is a value the domain calls
equal behaving as two distinct map keys.

**Rendering moves with equality.** `byte[].ToString()` is the type name, so two
different byte strings rendered identically and a failing row reported an actual
and an expected that read the same. Emitted records render their members
through `TrulicRender`, which shows a `Bytes` as hex at whatever depth it sits.
A comparison that can fail must produce a failure a reader can act on.

## Consequences

This changes the behaviour of programs that compile today.

- A shape carrying a `Bytes` now compares equal to a shape with equal content
  where it previously did not. `==` in domain logic, `check` predicates and
  `match` comparisons all change with it.
- **The rule reaches declared types, not bare operands.** `a == b` where both
  are typed `Bytes` goes through no emitted record, so it still compares by
  reference (#723). Fixing it needs the declared types of both operands at the
  binary site, and `ExpressionEmitter` has no type context there; a blanket
  rewrite is unsafe, because `==` legitimately compares an alias against its
  base and unifying those at `object` would turn a true comparison false. The
  boundary is stated in §3.7.5 rather than papered over.
- `GetHashCode` changes for every value carrying a `Bytes`, so a host keying a
  collection by such a value sees different bucketing.
- A `rejects` or `emits` row that passed against a payload the code never
  produced now fails. That is the defect being removed, and it surfaces as
  newly red rows in suites that were green.

No proof fingerprint, logic hash or proof cache moves: `LogicHasher` runs over
modules, not over emitted text.

## Enforcement

Trulic has no reference-equality operator, and it should not get one: reference
identity distinguishes values no domain rule can tell apart, the SMT layer
cannot encode it without a heap model, and `entity` identity already models
sameness explicitly and verifiably. So there is nothing to forbid in the
grammar. The risk is that `==` silently DEGRADES, which is what this whole
issue was.

`DeclaredEqualityGateTests` asks the question of the emitted program: for every
built-in type name — derived by reflecting `SymbolTable`'s own sets, so a
built-in added later is covered by construction — two values of equal content
must compare equal when the program runs. Clean is the default. `Bytes` is the
single baselined cell, against #723, asserted in both directions so the entry
fails and must be retired the day that lands.

A static check ("does this host type declare `op_Equality`?") was rejected: it
would baseline `byte[]` permanently, because #723 is fixed in the emitter and
never changes what `byte[]` is. Executing the comparison is the only form of
the question whose answer moves when the defect is fixed.

## Alternatives considered

**Comparing structurally at each verify site**, recursing through generic
arguments, declaration types and alias chains with each type resolved in its
declaring scope. This is what #589's fourth round proposed. It keeps every
resolution question alive at a site that has no business asking them, and it
fixes only the sites someone remembers to change — `emits` had the same defect
with no issue filed against it.

**Changing what `Bytes` lowers to**, so the host type carries value equality
itself. This is the same idea one layer deeper and would need no per-type
emission at all. It changes every `extern` signature and the emitted public
API, so it is a larger decision than this one and is not foreclosed by it.
