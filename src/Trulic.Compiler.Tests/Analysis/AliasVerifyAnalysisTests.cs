using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class AliasVerifyAnalysisTests
{
    [Theory]
    [InlineData("() == 1", "exactly one positional input")]
    [InlineData("(1, 2) == 1", "exactly one positional input")]
    [InlineData("(1) != 1", "supports only `==` and `rejects`")]
    [InlineData("(1) == 1 emits []", "supports only `==` and `rejects`")]
    [InlineData("(1) is 1 tagged [@PII]", "supports only `==` and `rejects`")]
    [InlineData("(1) rejects BoundaryError.Other", "not declared by a check")]
    [InlineData("(\"one\") == 1", "direct base type 'Integer'")]
    [InlineData("(1) == \"one\"", "direct base type 'Integer'")]
    [InlineData("it(1) == 1", "subject keyword 'it'")]
    public void InvalidAliasRow_IsRefusedAtAnalysis(string row, string message)
    {
        var module = TrulicParser.Parse($$"""
            module Test.AliasVerifyAnalysis

            error BoundaryError { NotPositive, Other }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive
              verify "boundary" { {{row}} }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Contains(errors, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void ValidAliasRows_AreAccepted()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasVerifyAnalysis

            error BoundaryError { NotPositive }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive
              verify "boundary" {
                (0) rejects BoundaryError.NotPositive
                (1) == 1
              }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void EmptyAliasVerifyBlock_IsRefusedAtAnalysis()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasVerifyAnalysis

            type Positive: Integer
              verify "empty" { }
            """);

        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error
                && d.Message.Contains("must contain an assertion", StringComparison.Ordinal));
    }
}
