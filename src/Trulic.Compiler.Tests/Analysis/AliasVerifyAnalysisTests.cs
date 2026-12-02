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

    /// <summary>An alias's verify header names the requirements its rows
    /// prove, as a function's does: the clause is no longer refused.</summary>
    [Fact]
    public void AliasVerifyHeaderWithFulfills_IsAccepted()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasVerifyAnalysis

            error BoundaryError { NotPositive }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive
              verify "boundary" fulfills("SPEC-1") { (1) == 1 }
            """);

        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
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
    public void RejectionOwner_IsPartOfTheDeclaredAliasOutcome()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasVerifyIdentity

            error Left { Invalid }
            error Right { Invalid }
            type Positive: Integer
              check value > 0 rejects Left.Invalid
              verify "wrong owner" { (0) rejects Right.Invalid }
            """);

        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation
                && d.Message.Contains("Right.Invalid", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BoundaryError.NotPositive(\"different\")")]
    [InlineData("BoundaryError.NotPositive { Message: \"different\" }")]
    public void RejectionPayload_IsRefusedAtItsExpectation(string rejection)
    {
        var module = TrulicParser.Parse($$"""
            module Test.AliasVerifyPayload

            error BoundaryError { NotPositive(Message: String) }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive("must be positive")
              verify "payload" { (0) rejects {{rejection}} }
            """);
        var expectedLocation = module.Declarations.OfType<Trulic.Compiler.Ast.TypeAliasDecl>()
            .Single().VerifyBlocks.Single().Assertions.Single().Expected.RejectsValue!.Location;

        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.TypeMismatch
                && d.Location == expectedLocation
                && d.Message.Contains("does not support rejection payload assertions", StringComparison.Ordinal));
    }

    [Fact]
    public void LexicalBinding_ShieldsAnAliasCallHead()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasShadow
            type Marker: String
            """);
        var target = new Trulic.Compiler.Ast.IdentifierExpr(
            "Marker", new Trulic.Compiler.Ast.SourceLocation(2, 1));

        Assert.Null(ModuleAnalysis.Build(module).AliasCall(
            target, new HashSet<string>(StringComparer.Ordinal) { "Marker" }));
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

    [Fact]
    public void GenericAliasRow_ExpectedValueMismatch_PrintsFullTypeArguments()
    {
        var module = TrulicParser.Parse("""
            module P
            type Pair: List<Integer>
              verify "pair" { ([1]) == ["x"] }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TypeMismatch)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Code} {d.Message}")
            .ToArray();

        Assert.Equal(
            [
                "3:28 Error TRULIC2004 The expected value of a verify row on type alias 'Pair' has type 'List<String>', but the alias requires its direct base type 'List<Integer>'.",
            ],
            errors);
    }

    [Fact]
    public void GenericAliasRow_InputMismatch_PrintsFullTypeArguments()
    {
        var module = TrulicParser.Parse("""
            module P
            type Pair: List<Integer>
              verify "pair" { (["x"]) == [1] }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TypeMismatch)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Code} {d.Message}")
            .ToArray();

        Assert.Equal(
            [
                "3:20 Error TRULIC2004 The input of a verify row on type alias 'Pair' has type 'List<String>', but the alias requires its direct base type 'List<Integer>'.",
            ],
            errors);
    }

    [Fact]
    public void GenericAliasRow_InputAndExpectedMismatch_ReportsBothWithFullTypeArguments()
    {
        var module = TrulicParser.Parse("""
            module P
            pure StringsByKey(): Map<String, List<String>>
              verify "ok" { () == Map { "a": ["x"] } }
            { return Map { "a": ["x"] }; }

            pure FlagsByKey(): Map<String, List<Boolean>>
              verify "ok" { () == Map { "a": [true] } }
            { return Map { "a": [true] }; }

            type Table: Map<String, List<Integer>>
              verify "table" { (StringsByKey()) == FlagsByKey() }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TypeMismatch)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Code} {d.Message}")
            .ToArray();

        Assert.Equal(
            [
                "11:21 Error TRULIC2004 The input of a verify row on type alias 'Table' has type 'Map<String, List<String>>', but the alias requires its direct base type 'Map<String, List<Integer>>'.",
                "11:40 Error TRULIC2004 The expected value of a verify row on type alias 'Table' has type 'Map<String, List<Boolean>>', but the alias requires its direct base type 'Map<String, List<Integer>>'.",
            ],
            errors);
    }

    [Theory]
    [InlineData("() == [1]")]
    [InlineData("([1], [2]) == [1]")]
    [InlineData("(value: [1]) == [1]")]
    public void GenericAliasRow_WrongInputShape_PrintsFullBaseTypeArguments(string row)
    {
        var module = TrulicParser.Parse($$"""
            module P
            type Pair: List<Integer>
              verify "pair" { {{row}} }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TypeMismatch)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Code} {d.Message}")
            .ToArray();

        Assert.Equal(
            [
                "3:19 Error TRULIC2004 A verify row on type alias 'Pair' requires exactly one positional input of type 'List<Integer>'.",
            ],
            errors);
    }

    [Fact]
    public void GenericAliasRow_MatchingTypes_AreAccepted()
    {
        var module = TrulicParser.Parse("""
            module P
            type Pair: List<Integer>
              verify "pair" { ([1]) == [1] }

            type Table: Map<String, List<Integer>>
              verify "table" { (Map { "a": [1] }) == Map { "a": [1] } }
            """);

        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }
}
