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
named-record variant and error construction, named-record destructuring, and —
the mirror of the row head above — the synthesized `_Init` head a projection's
`init { … }` block parses to (`Parser.Declarations.cs`), which names no
declaration at all. Its type is the projection's state, known at the
declaration, so it is answerable rather than declinable.

A `CallExpr` also carries one more source spelling than the five: a UFCS or
intrinsic call (`a.Sink(x)`) is a `CallExpr` over a `MemberAccessExpr`.
`SemanticAnalyzer` runs its consumers over rewritten modules, so that spelling
has been rewritten before any of the doors below see it — a consumer that runs
BEFORE the rewriter must handle it itself.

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
the node — and must never treat the shared spelling as an ambiguity either.**
The language resolves it, and one owner decides:
`VariantConstructionAnalyzer.VariantCallResolver`, which `ExpressionEmitter`
consults to choose between lowering a construction and lowering a call. Its
shadowing set holds every function, shape, entity, union, error, alias and
trait name in scope, so a bare spelling any of them shares is lowered as a
call, never as a construction.

So the question is what the *spelling* names in the *consuming module's* scope,
it has an answer, and each door looks it up rather than declining:

- `ModuleAnalysis.CallParameterSlots(target)` pairs a spelling's arguments with
  the parameters of the function it names. It withholds an answer only where
  the index genuinely cannot state a slot — two visible functions with
  different signatures under one spelling, or a parameter type name the
  consuming scope binds to a different declaration than the callee's scope
  does.
- `ModuleAnalysis` indexes variant and error payloads under their
  owner-qualified spelling, and that door answers where the call door does not.
- `Binding/PatternSlots` types a pattern position from its **subject**, never
  from its head's name — a pattern head names a variant of whatever the subject
  already is (#680, #696).
- `Binding/RowInputSlots` owns the transition verify row: `TransitionRowHead`
  identifies the synthesized head, and `OfTransition` pairs the row's inputs
  against the **entry** the row names.

Where a door does decline, the decline is not free: these consumers uphold *if
`compile check` passes, the emitted C# compiles*, so each decline site carries a
`probes/` entry recording which side of that line it lands on.

## Consequences

- Resolution is scoped, so an import alias, a selective import, and a
  module-local declaration of the same spelling are three different answers.
  Any test grid over these doors that is single-module is vacuous.
- **Declining on a shared spelling is a bug, not a safeguard.** The first
  version of this rule withheld the call door's answer wherever a constructor
  form claimed the same name. That silenced the check on positions the emitter
  had already resolved — `Ready(a / 2)` beside `pure Ready(k: Integer)` reached
  Roslyn as CS1503 with `compile check` clean — and it silenced them widely: the
  built-in `ExternFault.Unexpected` is in scope for every module in the
  language, and a variant of payload arity ≥ 2 cannot be spelled with
  parentheses at all ([ADR-0013](0013-arity-based-variant-construction.md);
  TRULIC2067 refuses it), so no such spelling was ever ambiguous.
  `CallSpellingResolutionTests` now pins that the call door and the resolver
  never both claim one node, in either direction.
- A consumer that asks only "does a constructor claim this name" is asking a
  question the language does not decide on. It must ask which declaration the
  spelling *resolves to* in this scope.

## Known gap

The synthesized transition-row head's "call-shaped, not a call" fact has an
owner (`RowInputSlots.TransitionRowHead`) that a consumer *may* ask, but
nothing makes it ask. Two consumers still re-derive it inline —
`ContractValidator.cs:127` and `ManifestEmitter.cs:798`, the latter as an
unguarded cast — and
`NumericNarrowingAnalyzer` asks the owner but then carries the answer itself in
a per-analysis set of declined nodes. A new consumer that walks `CallExpr`
nodes inherits no protection and must remember. (`SmtEncoder` and
`ConjectureSampler` do not make this test at all: they pair a row's inputs
against a function's parameters by arity, which is a different assumption about
the same position.) Making the synthesized head its own AST node kind would
make the decline structural — inherited by anything that switches on node kind.
