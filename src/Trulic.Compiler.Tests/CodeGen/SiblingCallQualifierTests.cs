using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The decline discipline of <see cref="SiblingCallQualifier"/> (#663).
/// Qualification is pinned end-to-end by <c>SiblingCallManifestE2ETests</c>
/// (emit → Roslyn → execute); these tests pin the SILENCE side at the rewriter
/// itself, by REFERENCE equality — the strongest "emits byte-identically"
/// claim: a declined expression is the same object, so the emitted manifest
/// text cannot differ by even one character.
/// </summary>
public class SiblingCallQualifierTests
{
    private static SiblingCallQualifier.Context Ctx(
        string[] functions, string[]? variants = null) =>
        new(
            new HashSet<string>(functions, StringComparer.Ordinal),
            new HashSet<string>(variants ?? [], StringComparer.Ordinal),
            "ProbeFunctions");

    private static AstNode Rewrite(string expression, SiblingCallQualifier.Context ctx) =>
        SiblingCallQualifier.Rewrite(
            TrulicParser.ParseExpression(expression), ctx,
            new HashSet<string>(StringComparer.Ordinal));

    private static AstNode Parse(string expression) => TrulicParser.ParseExpression(expression);

    // -----------------------------------------------------------------------
    // Qualification: the positive determination.
    // -----------------------------------------------------------------------

    [Fact]
    public void BareCall_ToAModuleFunction_IsQualifiedIntoTheFunctionsClass()
    {
        var rewritten = Rewrite("Bump(4)", Ctx(["Bump"]));
        var call = Assert.IsType<CallExpr>(rewritten);
        var target = Assert.IsType<QualifiedIdentifierExpr>(call.Target);
        Assert.Equal(["ProbeFunctions", "Bump"], target.Parts);
    }

    [Fact]
    public void NestedCall_UnderArithmetic_IsQualified()
    {
        var rewritten = Rewrite("Bump(1) + 2", Ctx(["Bump"]));
        var bin = Assert.IsType<BinaryExpr>(rewritten);
        var call = Assert.IsType<CallExpr>(bin.Left);
        Assert.IsType<QualifiedIdentifierExpr>(call.Target);
    }

    // -----------------------------------------------------------------------
    // Declines. Every decline must return the ORIGINAL node.
    // -----------------------------------------------------------------------

    [Fact]
    public void CallToANameNoFunctionOwns_IsReturnedUnchanged()
    {
        var node = Parse("Other(4)");
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.Same(node, rewritten);
    }

    [Fact]
    public void DottedCallTarget_IsNeverTouched()
    {
        // `Bump.Of(4)` — the head may be a value (a member path); the segments
        // alone never say which, so a dotted target is declined outright.
        var node = Parse("Bump.Of(4)");
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump", "Of"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.Same(node, rewritten);
    }

    [Fact]
    public void NameAVisibleVariantAlsoOwns_IsDeclined()
    {
        // `Ready(1)` with a visible variant `Ready` is a payload variant
        // construction with syntax identical to a call — qualifying it would
        // re-bind the construction to a function.
        var node = Parse("Ready(1)");
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Ready"], variants: ["Ready"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.Same(node, rewritten);
    }

    [Fact]
    public void LambdaParameter_ShadowingTheSibling_DeclinesInsideTheBody()
    {
        var node = Parse("items.map(Bump => Bump(1))");
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.Same(node, rewritten);
    }

    /// <summary>
    /// A PascalCase name in a pattern is a case, at the top and nested
    /// (#1241, D16), so an arm can no longer bind a name spelled like a
    /// sibling function: <c>Holds(Bump)</c> binds nothing, and the guard's
    /// and the body's <c>Bump(…)</c> are the sibling, qualified as anywhere.
    /// </summary>
    [Theory]
    [InlineData("match c {\n  Holds(Bump) when Bump(1) > 0 => Bump(2)\n  _ => 0\n}")]
    [InlineData("match c {\n  Holds(Box(Bump)) => Bump(2)\n  _ => 0\n}")]
    public void ACaseSpelledLikeTheSibling_BindsNothing_SoItsCallsAreQualified(string source)
    {
        var node = Parse(source);
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.NotSame(node, rewritten);
        var match = Assert.IsType<MatchExpr>(rewritten);
        var body = Assert.IsType<CallExpr>(Assert.IsType<ExprStatement>(match.Arms[0].Body).Expression);
        var target = Assert.IsType<QualifiedIdentifierExpr>(body.Target);
        Assert.Equal(["ProbeFunctions", "Bump"], target.Parts);
    }

    /// <summary>A lowercase binder is a value and never a sibling's
    /// spelling, so the arm's own reads stay as written.</summary>
    [Fact]
    public void ALowercaseArmBinding_IsReadAsTheValue()
    {
        var node = Parse("""
            match c {
              Holds(bump) when bump > 0 => bump
              _ => 0
            }
            """);
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.Same(node, rewritten);
    }

    [Fact]
    public void MatchArmPattern_IsNeverRewritten_EvenWhenItSpellsASiblingName()
    {
        // `Bump(x)` in PATTERN position binds, it does not invoke — the
        // pattern must survive untouched even though a sibling `Bump` exists.
        var node = Parse("""
            match c {
              Bump(x) => x
              _ => 0
            }
            """);
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal));
        Assert.Same(node, rewritten);
    }

    [Fact]
    public void ArmBodyCall_ToANonShadowedSibling_IsStillQualified()
    {
        // The shadow is per-arm and per-name: `Holds(x)` binds `x`, not
        // `Bump`, so the body's call still qualifies.
        var original = Assert.IsType<MatchExpr>(Parse("""
            match c {
              Holds(x) => Bump(x)
              _ => 0
            }
            """));
        var rewritten = SiblingCallQualifier.Rewrite(
            original, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal));
        var match = Assert.IsType<MatchExpr>(rewritten);
        var body = Assert.IsType<ExprStatement>(match.Arms[0].Body);
        var call = Assert.IsType<CallExpr>(body.Expression);
        var target = Assert.IsType<QualifiedIdentifierExpr>(call.Target);
        Assert.Equal(["ProbeFunctions", "Bump"], target.Parts);
        // The declined arm (`_ => 0`) is carried over as the original object.
        Assert.Same(original.Arms[1], match.Arms[1]);
    }

    [Fact]
    public void ShadowedName_AtTheRowRoot_Declines()
    {
        var node = Parse("Bump(4)");
        var rewritten = SiblingCallQualifier.Rewrite(
            node, Ctx(["Bump"]), new HashSet<string>(StringComparer.Ordinal) { "Bump" });
        Assert.Same(node, rewritten);
    }
}
