using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class RationalTypingTests
{
    [Theory]
    [InlineData("1 / 3")]
    [InlineData("0.1 * 0.2")]
    [InlineData("1 / 3 rounded HalfEven to 0")]
    public void FractionalComputation_HasRationalType(string expression)
    {
        var module = TrulicParser.Parse($$"""
            module RationalTyping
            pure Calculate(): Rational
              verify "value" { () == {{expression}} }
            { return {{expression}}; }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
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



