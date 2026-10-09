using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The binder's variant-VALUE typing (<c>ExpressionTypes.ResolveDeclaredType</c>
/// over <c>Union.Variant</c> and <c>Union.Variant(…)</c>): a two-segment head
/// that positively names a visible union/error whose next segment is one of
/// its variants denotes a value of that union — this is what lets an
/// un-annotated <c>let c = Channel.RowFailure</c> type. Every decline rule is
/// pinned alongside the positive cases: a head that is a value in scope keeps
/// its member-path meaning, and any competing claim on the head (aggregate,
/// alias, function, poisoned owner key, extra segments) returns null exactly
/// as before the widening.
/// </summary>
public class VariantValueTypingTests
{
    private const string Source = """
        module Test.VariantValue

        union Channel {
          RowFailure
          Defect(Code: Integer)
        }

        union Status {
          Idle
          Ready(Amount: Integer)
        }

        error OrderError {
          NotFound(Id: Integer)
        }

        shape Probe {
          RowFailure: Integer
        }
        """;

    private static readonly Dictionary<string, string> EmptyScope = new(System.StringComparer.Ordinal);

    private static string? Resolve(string expression, IReadOnlyDictionary<string, string>? scope = null)
    {
        var module = TrulicParser.Parse(Source);
        var analysis = ModuleAnalysis.Build(module);
        return ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression(expression), scope ?? EmptyScope, analysis);
    }

    [Fact]
    public void NullaryVariantValue_TypesAsItsUnion()
    {
        Assert.Equal("Channel", Resolve("Channel.RowFailure"));
    }

    [Fact]
    public void PayloadVariantConstruction_TypesAsItsUnion()
    {
        Assert.Equal("Status", Resolve("Status.Ready(1)"));
    }

    [Fact]
    public void ErrorVariantConstruction_TypesAsItsError()
    {
        Assert.Equal("OrderError", Resolve("OrderError.NotFound(4)"));
    }

    [Fact]
    public void HeadThatIsAValueInScope_KeepsItsMemberPathMeaning()
    {
        // The negative twin of the positive case above: the same spelling with
        // the head bound to a Probe resolves the FIELD's declared type, never
        // the union — a binding named like a union shadows it.
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
        {
            ["Channel"] = "Probe",
        };
        Assert.Equal("Integer", Resolve("Channel.RowFailure", scope));
    }

    [Fact]
    public void UnknownVariantSegment_Declines()
    {
        Assert.Null(Resolve("Channel.Missing"));
        Assert.Null(Resolve("Channel.Missing(1)"));
    }

    [Fact]
    public void ExtraSegments_Decline()
    {
        // The rewriter's post-qualification spelling and a module-prefixed
        // path both carry more than two segments; neither is the value form.
        Assert.Null(Resolve("Channel.Variants.RowFailure"));
        Assert.Null(Resolve("Lib.Channel.RowFailure"));
    }

    [Fact]
    public void HeadClaimedByAVisibleAggregate_Declines()
    {
        // A shape sharing the union's name makes `LineItem.Standard`-style
        // dotted members example references, not variant values.
        var module = TrulicParser.Parse("""
            module Test.Claimed

            union LineItem {
              Standard
            }

            shape LineItem {
              Standard: Integer
            }
            """);
        var analysis = ModuleAnalysis.Build(module);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("LineItem.Standard"), EmptyScope, analysis));
    }

    [Fact]
    public void HeadClaimedByAnAlias_Declines()
    {
        var module = TrulicParser.Parse("""
            module Test.Aliased

            union Status {
              Idle
            }

            type Status: Integer
            """);
        var analysis = ModuleAnalysis.Build(module);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Status.Idle"), EmptyScope, analysis));
    }

    [Fact]
    public void HeadClaimedByAFunction_Declines()
    {
        var module = TrulicParser.Parse("""
            module Test.Fn

            union Channel {
              RowFailure
            }

            pure Channel(n: Integer): Integer {
              return n;
            }
            """);
        var analysis = ModuleAnalysis.Build(module);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Channel.RowFailure"), EmptyScope, analysis));
    }

    [Fact]
    public void PoisonedOwnerKey_Declines()
    {
        // The widening artificially narrowed: two visible unions named
        // `Channel` declare `RowFailure` with DIFFERING payload shapes, so the
        // owner-keyed index poisons the (union, variant) key and the value
        // stays untyped — the differential twin of the positive case.
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.A
            import Test.B
            """);
        var a = TrulicParser.Parse("""
            module Test.A

            union Channel {
              RowFailure
            }
            """);
        var b = TrulicParser.Parse("""
            module Test.B

            union Channel {
              RowFailure(Code: Integer)
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, a, b]);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Channel.RowFailure"), EmptyScope, analysis));
    }

    [Fact]
    public void InferLetType_TypesAnUnannotatedLetFromAVariantValue()
    {
        var module = TrulicParser.Parse(Source);
        var analysis = ModuleAnalysis.Build(module);
        var let = (Compiler.Ast.LetStatement)TrulicParser.ParseStatement("let c = Channel.RowFailure;");
        Assert.Equal("Channel", ExpressionTypes.InferLetType(let, EmptyScope, analysis));
    }

    // -----------------------------------------------------------------------
    // COMPOSITION with call-return typing (#603). `Union.Variant(…)` and
    // `Qualifier.Function(…)` are the same syntactic shape, so the two
    // widenings share one CallExpr entry and must agree on who answers:
    // exactly one index may claim a spelling, the head being a value in scope
    // re-binds the whole reference, and a double claim declines.
    // -----------------------------------------------------------------------

    private const string LibSource = """
        module Test.Lib

        union Status {
          Idle
          Busy
        }

        pure StatusOf(n: Integer): Status {
          return Status.Idle;
        }
        """;

    private static string? ResolveWithLib(
        string consumerSource, string expression, IReadOnlyDictionary<string, string>? scope = null)
    {
        var consumer = TrulicParser.Parse(consumerSource);
        var lib = TrulicParser.Parse(LibSource);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, lib]);
        return ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression(expression), scope ?? EmptyScope, analysis);
    }

    [Fact]
    public void QualifiedImportedFunctionCall_TypesAsTheCalleesDeclaredReturn()
    {
        // The head is neither a value in scope nor a union claiming the next
        // segment, so the spelling is a function's — under the import's last
        // segment and under the full module path alike (#603).
        const string consumer = """
            module Test.Consumer

            import Test.Lib
            """;
        Assert.Equal("Status", ResolveWithLib(consumer, "Lib.StatusOf(1)"));
        Assert.Equal("Status", ResolveWithLib(consumer, "Test.Lib.StatusOf(1)"));
    }

    [Fact]
    public void SpellingClaimedByBothAVariantAndAnImportedFunction_Declines()
    {
        // A visible union `Lib` declares `StatusOf` AND the import qualifier
        // `Lib` indexes a function `StatusOf`: two live readings with
        // different types. The resolver declines rather than pick one.
        const string consumer = """
            module Test.Consumer

            import Test.Lib

            union Lib {
              StatusOf(N: Integer)
            }
            """;
        Assert.Null(ResolveWithLib(consumer, "Lib.StatusOf(1)"));
    }

    [Fact]
    public void FunctionHiddenByASelectiveImport_NeverClaimsASpelling()
    {
        // `import Test.Big { Big }` imports the TYPE only: the library's
        // `StatusOf` is not visible under any spelling (SymbolTable.ImportFrom
        // partitions the selective list), so it must neither poison the
        // consumer's own `StatusOf` — the local call types as Small — nor
        // answer for the qualified spellings the program cannot legally write.
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Big { Big }

            union Small {
              Draft
              Active
            }

            pure StatusOf(n: Integer): Small {
              return Small.Draft;
            }
            """);
        var lib = TrulicParser.Parse("""
            module Test.Big

            union Big {
              Draft
              Active
              Cancelled
            }

            pure StatusOf(n: Integer): Big {
              return Big.Draft;
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, lib]);
        Assert.Equal("Small", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("StatusOf(1)"), EmptyScope, analysis));
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Big.StatusOf(1)"), EmptyScope, analysis));
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Test.Big.StatusOf(1)"), EmptyScope, analysis));
    }

    [Fact]
    public void ImportedReturnTypeName_MeaningADifferentDeclarationHere_Declines()
    {
        // The index stores a return type's
        // SPELLING, and every consumer re-resolves that spelling in ITS OWN
        // scope. Where the two scopes bind the name to different declarations
        // the answer is about a type the callee never returns. Both faces:
        //
        //  (a) the library returns the BUILT-IN `Boolean` while the consumer
        //      retains a rejected `union Boolean { Yes No }` after TRULIC2003;
        //  (b) no built-in involved — the library returns its own `Status`
        //      and the consumer declares a DIFFERENT `Status`.
        //
        // Identity cannot be preserved through a bare name, so the spelling
        // declines. Declining only un-types; answering asserts a domain.
        const string shadowedBuiltIn = """
            module Z.Consumer

            import Other.Lib { IsReady }

            union Boolean {
              Yes
              No
            }
            """;
        const string builtInLib = """
            module Other.Lib

            pure IsReady(n: Integer): Boolean {
              return true;
            }
            """;
        var consumerA = TrulicParser.Parse(shadowedBuiltIn);
        var libA = TrulicParser.Parse(builtInLib);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("IsReady(1)"),
            EmptyScope,
            ModuleAnalysis.Build(consumerA, [consumerA, libA])));

        const string ownStatus = """
            module Z.Consumer

            import Other.Lib { StatusOf }

            union Status {
              Draft
              Active
              Cancelled
            }
            """;
        const string statusLib = """
            module Other.Lib

            union Status {
              Draft
              Active
            }

            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            """;
        var consumerB = TrulicParser.Parse(ownStatus);
        var libB = TrulicParser.Parse(statusLib);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("StatusOf(1)"),
            EmptyScope,
            ModuleAnalysis.Build(consumerB, [consumerB, libB])));
    }

    [Fact]
    public void ImportedReturnTypeName_MeaningTheSameDeclaration_StillTypes()
    {
        // The silence twin: the consumer imports the library unfiltered, so
        // `Status` here IS the library's `Status` — one declaration, two
        // spellings of the same thing. Identity is preserved, and the call
        // types exactly as before. Without this the decline would be a
        // blanket one on every imported callee.
        var consumer = TrulicParser.Parse("""
            module Z.Consumer

            import Other.Lib
            """);
        var lib = TrulicParser.Parse("""
            module Other.Lib

            union Status {
              Draft
              Active
            }

            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, lib]);
        Assert.Equal("Status", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("StatusOf(1)"), EmptyScope, analysis));
        Assert.Equal("Status", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Lib.StatusOf(1)"), EmptyScope, analysis));
    }

    [Fact]
    public void FunctionListedByASelectiveImport_StillClaimsItsSpellings()
    {
        // The visibility twin: the same library with `StatusOf` LISTED keeps
        // every behavior the unfiltered import has — the double claim on the
        // bare name declines (two visible functions, different returns), and
        // the qualified spellings resolve the imported function.
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Big { Big, StatusOf }

            union Small {
              Draft
              Active
            }

            pure StatusOf(n: Integer): Small {
              return Small.Draft;
            }
            """);
        var lib = TrulicParser.Parse("""
            module Test.Big

            union Big {
              Draft
              Active
              Cancelled
            }

            pure StatusOf(n: Integer): Big {
              return Big.Draft;
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, lib]);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("StatusOf(1)"), EmptyScope, analysis));
        Assert.Equal("Big", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Big.StatusOf(1)"), EmptyScope, analysis));
    }

    [Fact]
    public void RejectsBearingCallee_PoisonsItsSpellings()
    {
        // A rejecting callee's call does not denote its declared success type:
        // under rejection propagation it unwraps to T, but at a handling
        // `match` it is the host Result<T, E> with `Ok`/`Error` arms. A
        // position-free resolver cannot say which, so every spelling the
        // callee claims POISONS — never skips, or the consumer's same-named
        // non-rejecting sibling would answer for a call that might have meant
        // the rejecting one (the same rule a generic return follows).
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Rej

            union Small {
              Draft
            }

            pure StatusOf(n: Integer): Small {
              return Small.Draft;
            }
            """);
        var rej = TrulicParser.Parse("""
            module Test.Rej

            union Big {
              Draft
              Active
            }

            error RejError {
              Bad(Code: Integer)
            }

            pure StatusOf(n: Integer): Big
              rejects RejError
              check n >= 0
                rejects RejError.Bad(n)
            {
              return Big.Draft;
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, rej]);
        // Poisoned, not skipped: were the rejecting import merely skipped, the
        // local non-rejecting sibling would type the bare spelling as Small.
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("StatusOf(1)"), EmptyScope, analysis));
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Rej.StatusOf(1)"), EmptyScope, analysis));
    }

    [Fact]
    public void EmittingCallee_IsTypedAsItsDeclaredReturn_LikeItsNonEmittingSibling()
    {
        // A function that directly or transitively emits an intent returns
        // DomainOutcome<T> at the host boundary (FunctionEmitter wraps via
        // the same InferEmits map), but a call to it is hoisted at the call
        // site and read through `.Result` in every consumer position a body
        // has (#694, ExpressionEmitter.EmitHoistPrelude) — so the call
        // denotes the declared T exactly as a non-emitting sibling's does.
        // Direct and transitive emitters type under every spelling. (Until
        // #694 the index poisoned them, because a call site lowered verbatim.)
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Emit
            """);
        var lib = TrulicParser.Parse("""
            module Test.Emit

            union Ping {
              Pinged(N: Integer)
            }

            union Status {
              Draft
              Active
            }

            pure Send(n: Integer): Status {
              emit Ping.Pinged(n);
              return Status.Draft;
            }

            pure Relay(n: Integer): Status {
              return Send(n);
            }

            pure Quiet(n: Integer): Status {
              return Status.Active;
            }
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, lib]);
        // Direct emitter: bare and qualified spellings type.
        Assert.Equal("Status", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Send(1)"), EmptyScope, analysis));
        Assert.Equal("Status", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Emit.Send(1)"), EmptyScope, analysis));
        // Transitive emitter: same class, same answer.
        Assert.Equal("Status", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Relay(1)"), EmptyScope, analysis));
        // The non-emitting sibling, for the same answer.
        Assert.Equal("Status", ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Quiet(1)"), EmptyScope, analysis));
        // The emits index itself, which the call-site lowering's refusal
        // rule reads (TRULIC2139): the emitters answer true, the sibling false.
        Assert.True(analysis.CallEmits(TrulicParser.ParseExpression("Send")));
        Assert.True(analysis.CallEmits(TrulicParser.ParseExpression("Emit.Send")));
        Assert.True(analysis.CallEmits(TrulicParser.ParseExpression("Relay")));
        Assert.False(analysis.CallEmits(TrulicParser.ParseExpression("Quiet")));
    }

    [Fact]
    public void BareReturnExternCallee_PoisonsItsSpellings()
    {
        // Every extern returns Result at the host boundary — a bare-return
        // extern rejects ExternFault (ExternContracts.GetEffectiveRejects) —
        // so its declared return is not what a handling `match` sees either.
        // An extern declaring `Result<T, E>` outright is already refused by
        // the generic-return rule; the bare spelling must decline identically.
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Enc
            """);
        var enc = TrulicParser.Parse("""
            extern module Test.Enc impl "Enc.impl.cs"

            public extern Read(n: Integer): String
            """);
        var analysis = ModuleAnalysis.Build(consumer, [consumer, enc]);
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Read(1)"), EmptyScope, analysis));
        Assert.Null(ExpressionTypes.ResolveDeclaredType(
            TrulicParser.ParseExpression("Enc.Read(1)"), EmptyScope, analysis));
    }

    [Fact]
    public void QualifiedCallWithHeadInScope_KeepsItsMemberPathMeaning()
    {
        // `Lib.StatusOf(1)` with `Lib` bound to a VALUE is a member-path
        // (UFCS) spelling — the head re-binds the whole reference, so the
        // imported `Test.Lib.StatusOf`'s return type must not answer for it.
        const string consumer = """
            module Test.Consumer

            import Test.Lib
            """;
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
        {
            ["Lib"] = "Integer",
        };
        Assert.Null(ResolveWithLib(consumer, "Lib.StatusOf(1)", scope));
    }
}
