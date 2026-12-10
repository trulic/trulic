---
status: accepted
date: 2026-08-20
amended: 2026-12-10
---

# A call head is a spelling, not a call

> **Amendment 2026-12-10 ([ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md)).**
> The UFCS rewrite (`UfcsRewriter`) and `VariantCallResolver` are deleted; every consumer reads written syntax and asks the Typed IR (`BoundModule.ReceiverFunctionCall`, `BoundFacts.RowSlotsOf`) or lowered Core IR.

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
No rewrite lowers that spelling: every consumer sees it as written and asks the
typing which function a receiver call names (`BoundModule.ReceiverFunctionCall`,
[ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md)).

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
The question is what the *spelling* names in the *consuming module's* scope, and
that question has an answer, because analysis and codegen already read one
owner for it: `ImportBindings.QualifiersOf` plus the import's selective list
decide which qualifiers name which module's declarations, and
`VariantDomains.TypeDeclaringModule` decides which declaration a type name
binds to. `ExpressionEmitter`, `CSharpEmitter` and `ModuleAnalysis` all read
that owner — `ImportBindingsAgreementTests` holds the line — so a door that
resolves a spelling through it agrees with what is emitted.

`VariantConstructionAnalyzer.VariantCallResolver` is **not** that owner, and a
door must not be built on it. It is an emit-time *suppression* predicate:
`ExpressionEmitter` asks it whether to lower a construction instead of a call,
and its shadowing set — every function, shape, entity, union, error, alias and
trait name in scope — is applied to BARE names only. Its qualified arm reads
`ByQualified` off the spelling's last two segments with no shadowing test and
no import-qualifier test, so it calls a spelling a construction that the
emitter itself lowers as a call
(`probes/839-an-import-qualifier-read-as-a-variant-owner`, measured).
(`VariantCallResolver` was deleted in #1648; the emitter now reads Core IR directly.)

Brace-form resolution is shared by analysis and emission. For a collision
`Q.N`, a local union variant `Q.N` wins before an import qualifier. Otherwise
the import alias, short module name, or full module path resolves an imported
shape or entity. Parenthesised forms keep their call and variant rules because
their syntax denotes a different position.

Each door looks the spelling up rather than declining:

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
- The typing pass owns the transition verify row (#1241, AC4; this door was
  `Binding/RowInputSlots` until then): `VerifyAssertion.TransitionHead()`
  identifies the synthesized head, and the pass pairs the row's inputs against
  the **entry** the row names and records each slot
  (`BoundFacts.RowSlotsOf`), which the rules, the manifest emitter and the
  sampler read.

Where a door does decline, the decline is not free: these consumers uphold *if
Analysis passes, the emitted C# compiles*, so each decline site carries a
`probes/` entry recording which side of that line it lands on.

## Consequences

- Resolution is scoped, so an import alias, a selective import, and a
  module-local declaration of the same spelling are three different answers.
  Any test grid over these doors that is single-module is vacuous.
- **Declining on a shared spelling is a bug, not a safeguard.** The first
  version of this rule withheld the call door's answer wherever a constructor
  form claimed the same name. That silenced the check on positions the emitter
  had already resolved — `Ready(a / 2)` beside `pure Ready(k: Integer)` reached
  Roslyn as CS1503 with analysis clean — and it silenced them widely: the
  built-in `ExternFault.Unexpected` is in scope for every module in the
  language, and a variant of payload arity ≥ 2 cannot be spelled with
  parentheses at all ([ADR-0013](0013-arity-based-variant-construction.md);
  TRULIC2067 refuses it), so no such spelling was ever ambiguous.
  `CallSpellingResolutionTests` pins the claim that survived measurement, where
  both owners *do* claim one node — and the corpus is asserted to contain such
  nodes, or the sweep never asked the question. It pins it on two sides that
  `ModuleAnalysis.BuildCallParameterSlots` does not read: the qualifier is one
  this module's `import` declarations WRITE, taken from the declarations rather
  than from `ImportBindings.QualifiersOf`, and the EMITTED C# at that node binds
  to the function rather than to the variant factory the resolver claimed.
  Reading `QualifiersOf` for the expectation would state a tautology — the index
  keys its qualified entries by iterating that accessor, so a dropped qualifier
  removes the node from the sweep and an added one is admitted by both sides at
  once. The accessor's own contract is therefore not a corpus question and is
  pinned where it is declared, by `ImportBindingsAgreementTests`.
- A consumer that asks only "does a constructor claim this name" is asking a
  question the language does not decide on. It must ask which declaration the
  spelling *resolves to* in this scope.

## Known gap

The synthesized transition-row head's "call-shaped, not a call" fact has an
owner (`VerifyAssertion.TransitionHead()`) that a consumer *may* ask, but
nothing makes it ask. Two consumers still re-derive it inline —
`ContractValidator.cs:127` and `ManifestEmitter.cs:798`, the latter as an
unguarded cast — and
`NumericNarrowingAnalyzer` asks the owner but then carries the answer itself in
a per-analysis set of declined nodes. A new consumer that walks `CallExpr`
nodes inherits no protection and must remember. (`SmtEncoder` does not make
this test at all: it pairs a row's inputs against a function's parameters by
arity, which is a different assumption about the same position.
`ConjectureSampler` reads the slots the typing pass records, #1241.) Making the synthesized head its own AST node kind would
make the decline structural — inherited by anything that switches on node kind.
