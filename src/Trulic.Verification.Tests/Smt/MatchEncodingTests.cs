using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The <c>match</c> encoding in <see cref="SmtExprEncoder"/> (#897): a match in
/// an encoded position states its arms instead of refusing.
/// </summary>
/// <remarks>
/// <para>Each case runs a whole module through <see cref="VerifyRunner"/>, the
/// path <c>compile verify</c> takes, and asserts the fixture is analysis-clean
/// before reading a verdict — a module that does not compile would report no
/// verdict at all and every assertion below would pass over nothing.</para>
/// <para>The soundness pin is separate and reads the axioms themselves, because
/// the defect it guards against does not show as a refusal: it shows as an
/// uninhabited type reporting INHABITED, which is a <c>Verified</c> row that
/// looks exactly like a correct one.</para>
/// </remarks>
public class MatchEncodingTests
{
    // ---- through the real pipeline -----------------------------------------

    /// <summary>A match over a scalar subject with a literal arm discharges.</summary>
    [Fact]
    public void AMatchOverAScalar_WithALiteralArm_Discharges()
    {
        var run = Verify(
            "module Match.Scalar\n\n"
            + "shape Pair {\n"
            + "  A: Integer\n"
            + "  B: Integer\n"
            + "  check (match A {\n"
            + "    0 => true\n"
            + "    _ => B > 0\n"
            + "  }) rejects \"a non-zero A needs a positive B\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Pair");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// A match over a union whose arm reads its payload discharges, and the
    /// payload's value is what the arm's body reasons about.
    /// </summary>
    [Fact]
    public void AMatchOverAUnion_WithAPayloadArm_ReadsThePayload()
    {
        var run = Verify(
            "module Match.Payload\n\n"
            + "union Shape {\n"
            + "  Circle(Radius: Integer)\n"
            + "  Point\n"
            + "}\n\n"
            + "shape Box {\n"
            + "  Content: Shape\n"
            + "  check match Content {\n"
            + "    Circle(r) => r >= 0\n"
            + "    _ => true\n"
            + "  } rejects \"a circle radius is not negative\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// The differential half: the same shape narrowed so only an impossible
    /// payload satisfies it reports <c>Failed</c>, so the arm's body is really
    /// read rather than waved through.
    /// </summary>
    /// <remarks>
    /// <c>Verified</c> on a newly-typed obligation may mean "typed", not
    /// "proved" (docs/agents/testing.md), so the pair above and here is what
    /// separates the two.
    /// </remarks>
    [Fact]
    public void AMatchOverAUnion_WhoseArmCannotHold_Fails()
    {
        var run = Verify(
            "module Match.Impossible\n\n"
            + "union Shape {\n"
            + "  Circle(Radius: Integer)\n"
            + "}\n\n"
            + "shape Box {\n"
            + "  Content: Shape\n"
            + "  check match Content {\n"
            + "    Circle(r) => r > 0 && r < 0\n"
            + "  } rejects \"impossible\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Failed, result.State);
    }

    /// <summary>A guarded arm conjoins its guard to the arm's pattern.</summary>
    [Fact]
    public void AGuardedArm_ConjoinsItsGuard()
    {
        var run = Verify(
            "module Match.Guarded\n\n"
            + "union Shape {\n"
            + "  Circle(Radius: Integer)\n"
            + "  Point\n"
            + "}\n\n"
            + "shape Box {\n"
            + "  Content: Shape\n"
            + "  Limit: Integer\n"
            + "  check match Content {\n"
            + "    Circle(r) when r > Limit => false\n"
            + "    _ => true\n"
            + "  } rejects \"a circle over the limit\"\n"
            + "}\n");

        // Inhabited: a `Point`, or a circle inside the limit, satisfies it. The
        // guarded arm is what keeps the first arm from closing the type.
        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Box");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// A union match with no catch-all whose every arm rejects is UNINHABITED,
    /// and the exhaustiveness axiom is what says so.
    /// </summary>
    [Fact]
    public void AUnionMatchWithNoCatchAll_DecidesInhabitation()
    {
        var run = Verify(
            "module Match.Uninhabited\n\n"
            + "union Grade {\n"
            + "  Pass\n"
            + "  Merit\n"
            + "  Fail\n"
            + "}\n\n"
            + "type Nothing: Grade\n"
            + "  check match value {\n"
            + "    Pass => false\n"
            + "    Merit => false\n"
            + "    Fail => false\n"
            + "  } rejects \"no grade is accepted\"\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Nothing");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, result.Reason);
    }

    // ---- the refusals that remain ------------------------------------------

    /// <summary>
    /// A nested pattern refuses, and the refusal names the form.
    /// </summary>
    /// <remarks>
    /// Matching a payload against a pattern of its own needs a recogniser over
    /// the payload's sort, which this tier does not mint. Dropping the condition
    /// instead would make the arm match too often, so it declines.
    /// </remarks>
    [Fact]
    public void ANestedPattern_RefusesNamingTheForm()
    {
        var run = Verify(NestedPatternModule);

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains(
            "match arm payload pattern `CallExpr` is not encoded by the SMT expression encoder",
            result.Message,
            StringComparison.Ordinal);
    }

    /// <summary>The module the refusal above reads, shared with the census's own fixture.</summary>
    internal const string NestedPatternModule =
        "module Match.Nested\n\n"
        + "union Cell {\n"
        + "  One(Value: Integer)\n"
        + "  Empty\n"
        + "}\n\n"
        + "union Wrapper {\n"
        + "  Holds(Slot: Cell)\n"
        + "  Nothing\n"
        + "}\n\n"
        + "shape Holder {\n"
        + "  W: Wrapper\n"
        + "  check match W {\n"
        + "    Holds(One(v)) => v > 0\n"
        + "    _ => true\n"
        + "  } rejects \"a held cell is positive\"\n"
        + "}\n";

    /// <summary>
    /// Arms that leave the subject's domain open refuse rather than invent a
    /// value for the unmatched case.
    /// </summary>
    /// <remarks>
    /// Driven against the encoder directly, because no analysis-clean module
    /// reaches it: TRULIC2097 refuses a match no unguarded arm closes, so the
    /// language shuts this door before the encoder sees it. The line is what
    /// keeps the discharge a sound function of the match ON ITS OWN — the
    /// fall-through constant is unconstrained, so a caller that ever hands the
    /// encoder an open match must get a refusal and not a free value.
    /// </remarks>
    [Fact]
    public void ArmsThatDoNotCloseTheDomain_Refuse()
    {
        var location = new SourceLocation(1, 1);
        var subject = new IdentifierExpr("n", location);
        var openMatch = new MatchExpr(
            subject,
            [
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "0", location),
                    new BinaryExpr(subject, ">", new LiteralExpr(LiteralKind.Integer, "0", location), location),
                    new ExprStatement(new LiteralExpr(LiteralKind.Boolean, "true", location), location),
                    location),
            ],
            location);

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(ctx);
        var env = new Dictionary<string, Expr> { ["n"] = ctx.MkIntConst("n") };

        var refusal = Assert.Throws<EncoderUnknownException>(
            () => encoder.Encode(openMatch, env));

        Assert.Equal(
            "match arms do not close the subject's domain, so the value of an unmatched "
            + "subject is not encoded by the SMT expression encoder",
            refusal.Message);
    }

    /// <summary>
    /// A union match refuses when the encoder has no variant model, because the
    /// exhaustiveness axiom it would need has no list to range over.
    /// </summary>
    [Fact]
    public void AUnionMatchWithNoVariantModel_Refuses()
    {
        var location = new SourceLocation(1, 1);
        var subject = new IdentifierExpr("g", location);
        var unionMatch = new MatchExpr(
            subject,
            [
                new MatchArm(
                    new QualifiedIdentifierExpr(["Grade", "Variants", "Pass"], location),
                    null,
                    new ExprStatement(new LiteralExpr(LiteralKind.Boolean, "true", location), location),
                    location),
                new MatchArm(
                    new IdentifierExpr("_", location),
                    null,
                    new ExprStatement(new LiteralExpr(LiteralKind.Boolean, "false", location), location),
                    location),
            ],
            location);

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(ctx);
        var env = new Dictionary<string, Expr>
        {
            ["g"] = ctx.MkConst("g", ctx.MkUninterpretedSort("Grade")),
        };

        var refusal = Assert.Throws<EncoderUnknownException>(
            () => encoder.Encode(unionMatch, env));

        Assert.Contains(
            "match over `Grade` is not encoded by the SMT expression encoder",
            refusal.Message,
            StringComparison.Ordinal);
    }

    // ---- the soundness pin --------------------------------------------------

    /// <summary>
    /// The exhaustiveness axiom is what decides inhabitation: without it the
    /// solver sets every recogniser false, the match falls through to its
    /// unconstrained constant, and an uninhabited type reports INHABITED.
    /// </summary>
    /// <remarks>
    /// <para>The defect this guards against is not a refusal. It is a
    /// <c>Verified</c> row on a type that has no values, which reads exactly
    /// like a correct one — so nothing else in this class can see it. The test
    /// asserts BOTH directions over one encoding: the conjunction with the
    /// axioms is UNSAT, and the same conjunction with the exhaustiveness
    /// disjunct removed is SAT.</para>
    /// <para>The exclusivity axioms stay in the second solve, so the SAT answer
    /// is caused by the missing exhaustiveness and nothing else.</para>
    /// </remarks>
    [Fact]
    public void WithoutTheExhaustivenessAxiom_AnUninhabitedTypeReportsInhabited()
    {
        const string source =
            "module Match.Axiom\n\n"
            + "union Grade {\n"
            + "  Pass\n"
            + "  Merit\n"
            + "  Fail\n"
            + "}\n\n"
            + "type Nothing: Grade\n"
            + "  check match value {\n"
            + "    Pass => false\n"
            + "    Merit => false\n"
            + "    Fail => false\n"
            + "  } rejects \"no grade is accepted\"\n";

        var (analysis, alias) = AliasUnderTest(source, "Nothing");

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            analysis.MemberAliasChecks, new MatchVariantModel(analysis));

        var sort = SmtTypeMapping.SortFor(ctx, analysis.ResolveBaseTypeName(alias.BaseType.Name));
        var env = new Dictionary<string, Expr> { ["value"] = ctx.MkConst("value", sort) };
        var check = encoder.EncodeBool(Assert.Single(alias.Checks).Condition, env);

        var axioms = encoder.DomainAxioms.ToList();
        var exhaustiveness = Assert.Single(axioms, a => a.IsOr);
        var exclusivity = axioms.Where(a => !ReferenceEquals(a, exhaustiveness)).ToArray();
        Assert.NotEmpty(exclusivity);

        using (var withAxioms = ctx.MkSolver())
        {
            withAxioms.Assert(check);
            withAxioms.Assert(axioms.ToArray());
            Assert.Equal(Status.UNSATISFIABLE, withAxioms.Check());
        }

        using var withoutExhaustiveness = ctx.MkSolver();
        withoutExhaustiveness.Assert(check);
        withoutExhaustiveness.Assert(exclusivity);
        Assert.Equal(Status.SATISFIABLE, withoutExhaustiveness.Check());
    }

    /// <summary>
    /// Every effective variant of the subject's union is named by the
    /// exhaustiveness axiom, and no two of them can hold at once.
    /// </summary>
    [Fact]
    public void TheVariantAxioms_NameEveryEffectiveVariant()
    {
        const string source =
            "module Match.Axioms\n\n"
            + "union Grade {\n"
            + "  Pass\n"
            + "  Merit\n"
            + "  Fail\n"
            + "}\n\n"
            + "type Accepted: Grade\n"
            + "  check match value {\n"
            + "    Pass => true\n"
            + "    Merit => true\n"
            + "    Fail => false\n"
            + "  } rejects \"a failing grade is not accepted\"\n";

        var (analysis, alias) = AliasUnderTest(source, "Accepted");

        using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        var encoder = new SmtExprEncoder(
            ctx, fallback: null, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            analysis.MemberAliasChecks, new MatchVariantModel(analysis));

        var sort = SmtTypeMapping.SortFor(ctx, analysis.ResolveBaseTypeName(alias.BaseType.Name));
        var env = new Dictionary<string, Expr> { ["value"] = ctx.MkConst("value", sort) };
        encoder.EncodeBool(Assert.Single(alias.Checks).Condition, env);

        var axioms = encoder.DomainAxioms;
        var exhaustiveness = Assert.Single(axioms, a => a.IsOr);
        Assert.Equal(
            new[] { "is_Grade_Fail", "is_Grade_Merit", "is_Grade_Pass" },
            exhaustiveness.Args.Select(a => ((Expr)a).FuncDecl.Name.ToString())
                .OrderBy(n => n, StringComparer.Ordinal).ToArray());

        // Three variants give three unordered pairs, and the axiom list is the
        // disjunction plus exactly those.
        Assert.Equal(4, axioms.Count);
    }

    // ---- harness ------------------------------------------------------------

    /// <summary>
    /// Run one module through the production pipeline, asserting it is
    /// analysis-clean first.
    /// </summary>
    private static VerifyRun Verify(string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "trulic-match-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Module.trulic");
            File.WriteAllText(file, source.ReplaceLineEndings("\n"));

            var run = VerifyRunner.RunFiles([file]);
            var errors = run.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code + " " + d.Message)
                .ToList();
            Assert.True(errors.Count == 0,
                "the fixture is not analysis-clean, so it states nothing about the encoder:\n  "
                + string.Join("\n  ", errors));
            return run;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The analysis and the alias declaration a direct-encoding test works over,
    /// rewritten the way <c>ModuleVcGenerator</c> rewrites before discharge so
    /// the variant patterns carry their owner.
    /// </summary>
    private static (ModuleAnalysis Analysis, TypeAliasDecl Alias) AliasUnderTest(
        string source, string aliasName)
    {
        var parsed = TrulicParser.Parse(source.ReplaceLineEndings("\n"));
        var modules = new[] { parsed };
        var rewritten = UfcsRewriter.RewriteModule(parsed, allModules: modules);
        var analysis = ModuleAnalysis.Build(rewritten, modules);
        var alias = rewritten.Declarations.OfType<TypeAliasDecl>()
            .Single(a => a.Name == aliasName);
        return (analysis, alias);
    }
}
