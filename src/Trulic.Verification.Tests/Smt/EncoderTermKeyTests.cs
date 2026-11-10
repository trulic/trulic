using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Z3 gives a freed term's id to the next term it makes, so an id names a
/// term only while something holds it. <see cref="SmtExprEncoder"/> keys
/// what it knows about a term on the term itself. These tests free a term
/// the encoder made, collect, and make another term, which then takes the
/// freed id; what the encoder knew about the first must not pass to it.
/// A lost monotone fact makes the landing proof gate refuse a provable
/// landing ("Z3 does not read how the host rounds").
/// </summary>
public class EncoderTermKeyTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    // The binding frees what the finalizers released when it wraps the next
    // term Z3 makes, so after one throwaway term the next term made takes a
    // freed id. The throwaway is returned: a caller that reads ids above it
    // keeps it alive, or a later collection frees its id too.
    private static IntNum Collect(Context ctx)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return ctx.MkInt(int.MaxValue);
    }

    // Encoding `x / y` states the monotone facts of rnd(x / y) against 0,
    // x and y, each keyed by a term no axiom holds.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void EncodeQuotient(SmtExprEncoder encoder, Dictionary<string, Expr> env) =>
        encoder.Encode(new BinaryExpr(new IdentifierExpr("x", Loc), "/", new IdentifierExpr("y", Loc), Loc), env);

    [Fact]
    public void MonotoneFact_IsStated_AfterACollectionFreesTheTermsOfEarlierFacts()
    {
        using var ctx = new Context();
        var c = ctx.MkRealConst("c");
        var encoder = new SmtExprEncoder(ctx) { ReadsRoundedDivision = true };
        EncodeQuotient(encoder, new Dictionary<string, Expr>
        {
            ["x"] = ctx.MkRealConst("x"),
            ["y"] = ctx.MkRealConst("y"),
        });
        var rounding = Assert.Single(encoder.Roundings);
        Collect(ctx);

        var before = encoder.DomainAxioms.Count;
        encoder.RecordMonotoneFacts(rounding.Rounded, c);
        Assert.Equal(before + 2, encoder.DomainAxioms.Count);
        // The same facts again add nothing.
        encoder.RecordMonotoneFacts(rounding.Rounded, c);
        Assert.Equal(before + 2, encoder.DomainAxioms.Count);

        // x / y ≥ c with rnd(x / y) < c contradicts the monotone fact.
        using var solver = ctx.MkSolver();
        solver.Assert(encoder.DomainAxioms.ToArray());
        solver.Assert(ctx.MkGe(rounding.Exact, c), ctx.MkLt(rounding.Rounded, c));
        Assert.Equal(Status.UNSATISFIABLE, solver.Check());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SeedSum(SmtExprEncoder encoder, Context ctx, IntExpr x, IntExpr y) =>
        encoder.SeedBaseType(ctx.MkAdd(x, y), "Instant");

    [Fact]
    public void BaseType_DoesNotPass_ToATermMadeAfterTheSeededTermIsFreed()
    {
        using var ctx = new Context();
        var x = ctx.MkIntConst("x");
        var y = ctx.MkIntConst("y");
        var encoder = new SmtExprEncoder(ctx);
        SeedSum(encoder, ctx, x, y);
        Collect(ctx);

        var product = ctx.MkMul(x, y);
        Assert.Null(encoder.BaseTypeOf(product));
        Assert.Equal("Instant", encoder.BaseTypeOf(ctx.MkAdd(x, y)));
    }

    private const string PayloadSource = """
        module Keys.Payload

        shape Inner {
          Count: Integer
        }

        union Box {
          Full(Item: Inner)
          Empty
        }

        type Held: Box
          check match value {
            Full(i) => true
            Empty => false
          } rejects "empty"
        """;

    // The arm binds the payload of an input and reads nothing of it, so no
    // axiom holds the read.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void EncodeHeldCheck(SmtExprEncoder encoder, TypeAliasDecl alias, Expr value) =>
        encoder.EncodeBool(Assert.Single(alias.Checks).Condition, new Dictionary<string, Expr> { ["value"] = value });

    [Fact]
    public void AComputedReceiver_DoesNotTakeTheInputStatus_OfAFreedPayloadRead()
    {
        var parsed = TrulicParser.Parse(PayloadSource.ReplaceLineEndings("\n"));
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var modules = new[] { parsed };
        var rewritten = UfcsRewriter.RewriteModule(parsed, allModules: modules);
        var analysis = ModuleAnalysis.Build(rewritten, modules);
        var alias = rewritten.Declarations.OfType<TypeAliasDecl>().Single(a => a.Name == "Held");

        using var ctx = new Context();
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            analysis.MemberAliasChecks, new MatchVariantModel(analysis));
        var boxSort = SmtTypeMapping.SortFor(ctx, "Box");
        var innerSort = SmtTypeMapping.SortFor(ctx, "Inner");
        var value = ctx.MkConst("value", boxSort);
        // Every term the encoding makes takes an id between these two.
        var first = ctx.MkIntConst("first");
        EncodeHeldCheck(encoder, alias, value);
        var last = ctx.MkIntConst("last");
        var throwaway = Collect(ctx);

        // Values of Inner the body computes: no constant, no input's read.
        // Z3 hands out freed ids before fresh ones, so making them until one
        // takes a fresh id gives every freed id, the payload read's among
        // them, to one of them.
        var computed = new List<Expr>();
        for (var i = 0; computed.Count == 0 || computed[^1].Id < last.Id; i++)
        {
            Assert.True(i < 100_000, "Z3 still handed out freed ids after 100000 terms.");
            computed.Add(ctx.MkApp(ctx.MkFuncDecl($"computed{i}", boxSort, innerSort), value));
        }
        GC.KeepAlive(throwaway);
        Assert.True(
            computed.Exists(receiver => receiver.Id > first.Id && receiver.Id < last.Id),
            "No computed value took an id the encoding freed, so the test cannot show what it claims.");

        var before = encoder.DomainAxioms.Count;
        foreach (var receiver in computed)
        {
            encoder.Encode(
                new MemberAccessExpr(new IdentifierExpr("r", Loc), "Count", Loc),
                new Dictionary<string, Expr> { ["r"] = receiver });
        }

        // A field read off a computed value assumes no range: an input's
        // Integer field would add its width bound.
        Assert.Equal(before, encoder.DomainAxioms.Count);
    }
}
