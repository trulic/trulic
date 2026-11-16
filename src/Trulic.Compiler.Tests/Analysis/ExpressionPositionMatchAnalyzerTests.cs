using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for TRULIC2050 (#340): a <c>match</c> in expression position whose arm
/// body is not expression-emittable. Drives the analyzer directly so unrelated
/// semantic diagnostics do not interfere.
/// </summary>
public class ExpressionPositionMatchAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        ExpressionPositionMatchAnalyzer.Analyze(TrulicParser.Parse(source));

    private static List<Diagnostic> Errors(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.NonExpressionMatchArm).ToList();

    [Fact]
    public void BlockBodiedArm_InExpressionPosition_IsRejected()
    {
        // The match is an operand of `==`, so it is a sub-expression (expression
        // position); its arm bodies are blocks.
        var errors = Errors("""
            module Test.M
            pure Fn(x: Integer): Boolean
            {
              return (match x {
                1 => { true; }
                _ => { false; }
              }) == true;
            }
            """);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Equal(DiagnosticSeverity.Error, e.Severity));
        Assert.All(errors, e =>
        {
            Assert.True(e.Location.Line > 0, "diagnostic has no line");
            Assert.True(e.Location.Column > 0, "diagnostic has no column");
        });
        Assert.All(errors, e => Assert.Contains("expression body", e.Message, StringComparison.Ordinal));
        Assert.All(errors, e => Assert.Contains("block", e.Message, StringComparison.Ordinal));
        Assert.All(errors, e => Assert.NotNull(e.Help));
        // Both arms reported, each at its own (distinct) location.
        Assert.Equal(2, errors.Select(e => e.Location.Line).Distinct().Count());
    }

    [Fact]
    public void ExpressionBodiedArms_InExpressionPosition_AreAccepted()
    {
        var errors = Errors("""
            module Test.M
            pure Fn(x: Integer): Integer
            {
              return (match x {
                1 => 10
                _ => 20
              }) + 1;
            }
            """);

        Assert.Empty(errors);
    }

    [Fact]
    public void StatementShapedMatch_InStatementPosition_IsAccepted()
    {
        // The match is the function body (a bare statement), so its arms may be
        // blocks that return — the normal, valid pattern.
        var errors = Errors("""
            module Test.M
            pure Fn(x: Integer): Integer
            {
              match x {
                1 => { return 10; }
                _ => { return 20; }
              };
            }
            """);

        Assert.Empty(errors);
    }

    [Fact]
    public void LetBoundMatch_WithBlockArms_IsRejected()
    {
        // A `let` value is an expression position (it lowers to `var y = …;`).
        var errors = Errors("""
            module Test.M
            pure Fn(x: Integer): Integer
            {
              let y = match x {
                1 => { 1; }
                _ => { 2; }
              };
              return y;
            }
            """);

        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void NestedMatch_InExpressionPositionInsideStatementMatchArm_IsRejected()
    {
        // Outer match is in statement position (block arms OK). The inner match
        // is an argument to `Some(...)`, so it is in expression position and its
        // block arms are illegal.
        var errors = Errors("""
            module Test.M
            pure Fn(x: Integer, y: Integer): Option<Integer>
            {
              match x {
                1 => { return Some(match y {
                          2 => { 0; }
                          _ => { 1; }
                       }); }
                _ => { return None; }
              };
            }
            """);

        // Only the two inner (expression-position) arms are flagged; the outer
        // arms are valid in statement position.
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void NamesTheOffendingArmKind_InMessage()
    {
        // A bare `reject` arm body in expression position names its kind.
        var errors = Errors("""
            module Test.M
            error E { Bad }
            pure Fn(x: Integer): Integer
              rejects E
            {
              return (match x {
                1 => reject E.Bad
                _ => 0
              }) + 1;
            }
            """);

        Assert.Single(errors);
        Assert.Contains("`reject`", errors[0].Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A bare <c>it</c> is an expression body wherever it stands. Outside a
    /// row the one refusal is the scope rule's TRULIC2069 at the <c>it</c>;
    /// the rows themselves are crossed in <c>SubjectApplicationArityGridTests</c>.
    /// </summary>
    [Fact]
    public void ABareItArm_OutsideARow_IsRefusedOnlyByTheScopeRule()
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.M
            pure Fn(x: Integer): Integer
              verify "rows" {
                (2) == 1
              }
            {
              return (match x {
                1 => it
                _ => 0
              }) + 1;
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.SubjectKeywordOutsideVerify, error.Code);
        Assert.Equal(new SourceLocation(8, 10), error.Location);
    }
}
