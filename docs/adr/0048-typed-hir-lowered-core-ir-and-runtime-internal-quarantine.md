---
status: accepted
date: 2026-12-10
amended: 2026-12-15
---

# Typed IR and lowered Core IR; `Trulic.Runtime.Internal` quarantine

> **Amendment 2026-12-15 (#1651, #1652; [ADR-0051](0051-lossless-concrete-syntax-tree.md)).** `src/Trulic.Compiler/Ast/`
> and `TransitionDecoration.Expand` are deleted. The first tier of the pipeline is now the lossless concrete syntax tree
> (`Syntax/Tree/` + `Syntax/Views/`, wrapped by `ParsedModule`), which carries no fold provenance marks.
> `TransitionDecoration.Fold` computes decoration folds over CST views and `HirBinder` binds them directly into
> `BoundTransitions`.

## Context

The compiler middle end typed a module, then ran a UFCS rewrite over it. The rewrite turned each receiver call into a plain call, qualified bare case names, and stamped its decisions on syntax nodes as `internal object?` fields: the coverage domain of a `match`, the rejection handling of a `match` over a rejecting call, the column types of a `table`, the case a `transitions` arrow enters. A cache of pre-rewrite typings and a binder-shadow renamer kept the two trees in step. Every consumer had to know which tree it read, and a pass that read the wrong one saw a different spelling of the same program. The C# emitter rebuilt each domain construct from the rewritten tree and kept per-body state in `[ThreadStatic]` fields.

`Trulic.Runtime` also mixed two audiences in one namespace: the domain types a host uses (`Option<T>`, `Result<T, E>`, `DomainOutcome<T>`) and the helpers only generated code and the verification runtime call.

## Decision

The middle end has two tiers, and the syntax tree carries no semantic decision fields.

```
AST (written syntax + spans + fold/projection provenance)
  └─ HirBinder ─ HirTyping (one pass per module) → BoundFacts
       └─ Typed IR (`Hir/`): BoundModule / BoundDecl / BoundExpr / BoundPattern
            ├─ Analysis/, Docs/, Trulic.Lsp, Trulic.Verification (SMT encoder, sampler)
            └─ CoreLowerer → Core IR (`CoreIr/`): CoreModule / CoreDecision / CoreStateMachine
                 └─ CodeGen/ (IndentedCodeWriter + CoreEmitContext) → C#
```

- **Typed IR** (`Trulic.Compiler.Hir`). `HirBinder` binds each written module. `HirTyping` walks each expression root once and writes its decisions into the module's `BoundFacts`; `HirReader` is the scope walk that pass uses and that later readers use over a typed module. Each node keeps its written syntax and records its symbol, type, conversion, alias landing, receiver call and scope. Domain constructs stay nodes, so documentation and the language server never rebuild them. A decision about syntax is a `Hir/` record, such as `RejectionHandling`; `Ast/` carries no semantic decision fields (`object?` stamps or resolved case names).
- **Core IR** (`Trulic.Compiler.CoreIr`). `CoreLowerer` lowers a `BoundModule` to explicit tests, bindings and state machines with unique locals. Every emitter writes each value of the C# from it on an `IndentedCodeWriter`, with per-body state in a `CoreEmitContext`. No compiler state is `[ThreadStatic]`.
- **No rewrite.** Analysis, the SMT encoder and the emitters read the module as written and ask the typing what it leaves implicit (the case a pattern names, what a `match` decides). The compiler still resolves a declared function in method form for the migration in [ADR-0082](0082-call-declared-functions-by-name.md). The logic hash writes each declaration from its Typed IR. `Analysis/` and `Docs/` do not reference `CodeGen/`; a fact both need lives in `Naming/` or `Lowering/`.
- **Runtime quarantine.** The top-level `Trulic.Runtime` namespace holds host-facing domain types only. The helpers generated code calls, the markers it implements and the verification plumbing live under `Trulic.Runtime.Internal`, marked `[EditorBrowsable(EditorBrowsableState.Never)]`. `PublicAPI.Shipped.txt` and the public API analyzer pin the surface; `RuntimeAbiTests` pins what the top-level namespace exports ([architecture §6](../architecture.md#6-runtime-abi)).

This amends [ADR-0030](0030-a-call-head-is-a-spelling-not-a-call.md), which described consumers that ran before or after the rewrite.

## Alternatives rejected

- **Keep the rewrite and stamp its decisions on syntax.** Two trees of one program gave each consumer a tier to choose, and `object?` stamps hid the type of each decision from the compiler.
- **Emit C# from the Typed IR.** The emitters then decide how a `match`, a `table` or a `transitions` block runs, and each one decides it again. Core IR decides it once.
- **One IR for every reader.** Documentation and the language server need the domain construct as written; the emitter needs it lowered. Each tier serves one of the two.
- **`InternalsVisibleTo` for generated code.** A host assembly has an arbitrary name, so the runtime cannot name it. A public type the editor hides is the narrowest surface generated code can call.

## Consequences

- A pass reads one tree. `Ast/` holds written syntax, spans, and the small provenance marks of the decoration fold (`Decorating`, `Inherited`, `ClauseCopy`, `LentParameters`, `WrittenCapabilities`). A check owner is a `CheckOwner` record over the written declaration, not syntax (#1651).
- The SMT encoder and the conjecture sampler read the Typed IR over the written module (`Smt/EngineModules`), not the Core IR. Migrating SMT encoding onto Core IR remains follow-up work.
- `TransitionDecoration.Expand` still folds each decorating `transitions on` block into its host before typing. It is a fold of syntax, and it shares the written clause nodes.
- Pipelines that build their own analyses, such as `CSharpEmitter` and `CodeGenPipeline`, still bind and type modules independently of `SemanticAnalyzer`; sharing `AnalysisResult.Hir` across those entry points remains follow-up work.
- `LogicHasher` writes each declaration from its Typed IR, and a written node it is given alone from its syntax, with one explicit case per node kind and no reflection. A node kind with no case stops the hash (`LogicHasher.UnformedNodeException`) instead of dropping out of it. Moving to these forms changed every recorded Logic Hash once, and `mutation-baseline.json` was measured again.
