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
            .Select(leaf => leaf is ExprStatement { Expression: var inner } ? inner : leaf)
            .ToDictionary(leaf => Trulic.Compiler.CodeGen.TrulicExpressionFormatter.Format(leaf));
        var (element, accumulator) = (leaves["x"], leaves["acc"]);

        Assert.Equal("Decimal", typed.SlotAt(element)?.Type.Format());
        Assert.IsType<Conversion.Widen>(typed.ConversionAt(element));
        Assert.Equal("Decimal", typed.SlotAt(accumulator)?.Type.Format());
        Assert.IsType<Conversion.None>(typed.ConversionAt(accumulator));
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
