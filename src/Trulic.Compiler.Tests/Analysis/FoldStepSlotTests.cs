using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>fold</c> step's body is a slot of the accumulator, and the typing
/// pass checks it there (#1241, AC4): the table records, at each result of
/// the body, the accumulator as its slot and the conversion that lands it,
/// so the rule that refuses a result of another type reads the table rather
/// than typing the body again.
/// </summary>
public class FoldStepSlotTests
{
    private static AnalysisResult Analyze(string body) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Fold\n\n" + body)]);

    private static TypedModule Table(AnalysisResult result) =>
        result.Analyses!.For(result.Analyses.Modules.Single(m => m.Name == "Test.Fold")).Typed;

    private static IEnumerable<AstNode> Nodes(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var descendant in Nodes(child))
                yield return descendant;
    }

    private static IfExpr StepBody(AnalysisResult result) =>
        result.Modules.Single().Declarations.OfType<FunctionDecl>()
            .SelectMany(function => Nodes(function.Body!)).OfType<IfExpr>().Single();

    [Fact]
    public void EachResultOfTheStep_IsCheckedAtTheAccumulator_WithItsConversion()
    {
        var result = Analyze("""
            pure Total(xs: List<Integer>): Decimal
              verify "two" { ([1, 2]) == 2.0 }
            {
              return xs.fold(0.0, acc => x => if (x > 1) { x } else { acc });
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var typed = Table(result);
        var leaves = ResultFlow.Leaves(StepBody(result))
            .ToDictionary(leaf => Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(leaf));
        var (element, accumulator) = (leaves["x"], leaves["acc"]);

        Assert.Equal("Decimal", typed.SlotAt(element)!.Type.Format());
        Assert.IsType<Conversion.Widen>(typed.ConversionAt(element));
        Assert.Equal("Decimal", typed.SlotAt(accumulator)!.Type.Format());
        Assert.IsType<Conversion.None>(typed.ConversionAt(accumulator));
    }

    /// <summary>
    /// A step that builds a list with a branch inside it lands each result
    /// of that branch at the list's element, however the list is built: an
    /// item added to the accumulator, a list literal, and a
    /// <c>List.Repeat</c> item (<see cref="TypedModule.ResultsAt"/>).
    /// </summary>
    [Fact]
    public void ABranchInsideAListTheStepBuilds_IsCheckedAtTheElement()
    {
        var result = Analyze("""
            pure Scaled(xs: List<Integer>): List<Decimal>
            {
              return xs.fold([0.5], acc => x => if (x > 1) {
                acc.add(if (x > 2) { x } else { 3 })
              } else {
                if (x > 0) { [if (x > 5) { x } else { 4 }] } else { List.Repeat(if (x < 0) { x } else { 7 }, 2) }
              });
            }
            """);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var typed = Table(result);
        var function = result.Modules.Single().Declarations.OfType<FunctionDecl>().Single();
        var constants = Nodes(function.Body!).OfType<LiteralExpr>()
            .Where(literal => literal.RawValue is "3" or "4" or "7")
            .ToList();

        Assert.Equal(3, constants.Count);
        Assert.All(constants, constant => Assert.Equal("Decimal", typed.SlotAt(constant)!.Type.Format()));
    }

    /// <summary>The other side: a list the step builds whose branch yields
    /// another declaration is refused at that result.</summary>
    [Fact]
    public void ABranchInsideAListTheStepBuilds_OfAnotherDeclaration_IsRefused()
    {
        var result = Analyze("""
            shape A {
              N: Integer
            }

            shape B {
              N: Integer
            }

            pure Pick(xs: List<Integer>, a: A, b: B): List<A>
            {
              return xs.fold([a], acc => x => acc.add(if (x > 1) { b } else { a }));
            }
            """);

        var refusal = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
    }

    [Fact]
    public void AResultOfAnotherDeclaration_IsRefusedOnce_AtTheResult()
    {
        var result = Analyze("""
            shape A {
              N: Integer
            }

            shape B {
              N: Integer
            }

            pure Pick(xs: List<Integer>, a: A, b: B): A
            {
              return xs.fold(a, acc => x => if (x > 1) { b } else { acc });
            }
            """);

        var refusal = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, refusal.Code);
        Assert.Contains("the seed of 'fold'", refusal.Message, StringComparison.Ordinal);
        Assert.Equal((13, 46), (refusal.Location.Line, refusal.Location.Column));
    }
}
