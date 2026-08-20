---
status: accepted
date: 2026-08-20
---

# A call head is a spelling, not a call

Trulic has no dedicated construction syntax. A head followed by parentheses
parses to one AST node — `CallExpr` — no matter which construct the author
wrote, and a head followed by braces parses to one other node, `ConstructExpr`.
Neither node carries the identity of what it constructs; both carry a name and
a payload.

`CallExpr` is written by five different things:

| Written as | Construct |
| --- | --- |
| `Sink(a / 2)` | function call |
| `Signal.Ready(a / 2)` | positional variant construction ([ADR-0013](0013-arity-based-variant-construction.md): permitted at payload arity ≤ 1) |
| `E.Bad(a / 2)` | positional error form |
| `Ready(2 / 1) => …` | positional pattern destructuring |
| `Go(Doc.Start, 10 / 4) is { … }` | the synthesized head of a transition verify row — call-**shaped**, and not a construct at all |

`ConstructExpr` is written by record construction (`Box { Size: … }`),
named-record variant and error construction, and named-record destructuring.

ADR-0013 chose *which* of the positional and named-record forms is legal at
each payload arity. It did not say what a consumer should do when it meets one
of these nodes, and nothing else did either. The gap showed up as a class of
defect rather than a single bug: a consumer asks "is this node a call", answers
it by resolving `call.Target`'s name against a module-wide function table, and
is wrong at every door it did not have in mind. #839 is one instance — a
narrowing division reaching the SMT encoder unchecked — and the same shape
recurred at five more positions in the same walk.

## Decision

**A consumer must never classify a `CallExpr` or a `ConstructExpr` by testing
the node.** The question is what the *spelling* names in the *consuming
module's* scope, and it is answered from the declarations, by an owner:

- `ModuleAnalysis.CallParameterSlots(target)` pairs a spelling's arguments with
  the parameters of the function it names. It **poisons** — declines to answer
  about — any spelling that a declared union variant, error variant, or extern
  fault also claims, because at that spelling the two constructs are
  indistinguishable without the answer the consumer came to get.
- `ModuleAnalysis` indexes variant and error payloads under their
  owner-qualified spelling, which is unambiguous, so the constructor doors stay
  answerable after the poison closes the bare one.
- `Binding/PatternSlots` types a pattern position from its **subject**, never
  from its head's name — a pattern head names a variant of whatever the subject
  already is (#680, #696).
- `Binding/RowInputSlots` owns the transition verify row: `TransitionRowHead`
  identifies the synthesized head, and `OfTransition` pairs the row's inputs
  against the **entry** the row names.

Every one of these declines rather than guesses. A decline is not free: these
consumers uphold *if `compile check` passes, the emitted C# compiles*, so each
decline site carries a `probes/` entry recording which side of that line it
lands on.

## Consequences

- Resolution is scoped, so an import alias, a selective import, and a
  module-local declaration of the same spelling are three different answers.
  Any test grid over these doors that is single-module is vacuous.
- The poison costs real coverage: a spelling shared by a function and a
  constructor form is checked at neither door. It is kept as narrow as the
  ambiguity actually is — declared unions and errors plus extern faults, not
  built-in union domains and not transition entries, which no bare spelling can
  name — and its width is measured against the samples corpus by
  `CallSpellingPoisonWidthTests` rather than assumed.
- The transition row head is declined **by position**, by the one consumer that
  walks it, not by poisoning the entry's spelling: poisoning it cost every
  module an ordinary function that happened to share an entry name. This leaves
  the decline per-consumer rather than structural — see below.
- **Known gap: the decline is per-consumer, not structural.** The row head's
  "call-shaped, not a call" fact has an owner
  (`RowInputSlots.TransitionRowHead`) that a consumer *may* ask, but nothing
  makes it ask. Three consumers still re-derive it inline —
  `TypeChecker.CheckTransitionVerifyInputs`, `ContractValidator.cs:127`, and
  `ManifestEmitter.cs:798`, the last as an unguarded cast — and
  `NumericNarrowingAnalyzer` asks the owner but then has to carry the answer
  itself, in a per-analysis set of declined nodes. A new consumer that walks
  `CallExpr` nodes inherits no protection and must remember. (`SmtEncoder` and
  `ConjectureSampler` do not make this test at all: they pair a row's inputs
  against a function's parameters by arity, which is a different assumption
  about the same position.) Making the synthesized head its own AST node kind
  would make the decline structural — inherited by anything that switches on
  node kind — and is the standing fix; it is not taken here because it touches
  the parser and every consumer at once.
