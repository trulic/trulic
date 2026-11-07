using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class RationalTypingTests
{
    // Token arithmetic crosses whole and fractional literals. Bound Rational operands are crossed in ExpressionTypesBoundResultTests.
    public static IEnumerable<object[]> LiteralComputationCells()
    {
        foreach (var left in new[] { "2", "0.1" })
        foreach (var right in new[] { "3", "0.2" })
        foreach (var op in new[] { "+", "-", "*", "/" })
            yield return [left + " " + op + " " + right,
                left == "2" && right == "3" && op != "/" ? "Integer" : "Rational"];
        foreach (var input in new[] { "2", "0.1", "1 / 3" })
        foreach (var mode in Enum.GetNames<Trulic.Runtime.TrulicRounding>())
        foreach (var places in new[] { 0, 2 })
        foreach (var operand in new[] { input, "(" + input + ")" })
            yield return [$"{operand} rounded {mode} to {places}", "Rational"];
        yield return ["1 / 3", "Rational"];
        yield return ["4 / 2", "Rational"];
    }

    [Fact]
    public void LiteralComputationPopulation()
    {
        var cells = LiteralComputationCells().ToArray();
        Assert.Equal(102, cells.Length);
        Assert.Equal(3, cells.Count(cell => (string)cell[1] == "Integer"));
        Assert.Equal(99, cells.Count(cell => (string)cell[1] == "Rational"));
    }

    [Theory]
    [MemberData(nameof(LiteralComputationCells))]
    public void FractionalComputation_HasRationalType(string expression, string expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalTyping
            pure Calculate(): Rational
              verify "value" { () == {{expression}} }
            { return {{expression}}; }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var typedModule = Assert.Single(result.Analyses!.Modules);
        var analysis = result.Analyses.For(typedModule);
        var function = Assert.Single(typedModule.Declarations.OfType<FunctionDecl>());
        var value = Assert.Single(function.Body!.Statements.OfType<ReturnStatement>()).Value;
        Assert.Equal(expected, Assert.IsType<BoundType>(analysis.Typed.TypeOf(value)).Type.Name);
        Assert.Equal(expected, ExpressionTypes.TypeNameOf(value, new Dictionary<string, string>(), analysis));
    }
    [Theory]
    [InlineData("Decimal")]
    [InlineData("Integer")]
    public void Computation_DoesNotImplicitlyNarrow(string destination)
    {
        var module = TrulicParser.Parse($$"""
            module NoLoss
            pure Bad(x: Rational): {{destination}}
              verify "exact input" { (1) == 1 }
            { return x; }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        var error = Assert.Single(errors);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Contains("Rational", error.Message, StringComparison.Ordinal);
        Assert.True(error.Location.Line > 0);
    }
    [Fact]
    public void RoundedDivisor_IsComparedToOneExactly()
    {
        Assert.IsType<RoundedExpr>(TrulicParser.ParseExpression(
            "1 / 1.0000000000000000000000000000001 rounded Floor to 0"));
    }}



