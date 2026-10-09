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
    public void AliasVerifyHeaderWithFulfills_IsRefusedAtAnalysis()
    {
        var module = TrulicParser.Parse("""
            module Test.AliasVerifyAnalysis

            error BoundaryError { NotPositive }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive
              verify "boundary" fulfills("SPEC-1") { (1) == 1 }
            """);

        var error = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal(DiagnosticCodes.TypeMismatch, error.Code);
        Assert.Equal("Type-alias verify block 'boundary' cannot declare `fulfills` targets.", error.Message);
        Assert.Equal((6, 3), (error.Location.Line, error.Location.Column));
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
    public void ResultBearingAstAlias_CannotAttachConstructionRows()
    {
        var parsed = TrulicParser.Parse("""
            module Test.ResultAliasVerify

            error BoundaryError { NotPositive }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive
              verify "boundary" { (1) == 1 }
            """);
        var alias = parsed.Declarations.OfType<Trulic.Compiler.Ast.TypeAliasDecl>().Single()
            with { RejectsType = Trulic.Compiler.Ast.TypeRef.Simple("BoundaryError") };
        var module = parsed with
        {
            Declarations = parsed.Declarations
                .Select(declaration => declaration is Trulic.Compiler.Ast.TypeAliasDecl ? alias : declaration)
                .ToList(),
        };

        Assert.Contains(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.TypeMismatch
                && d.Message.Contains("cannot declare construction verify blocks", StringComparison.Ordinal));
    }

    [Fact]
    public void ResultBearingAstAlias_CallKeepsTheFactoryResultType()
    {
        var parsed = TrulicParser.Parse("""
            module Test.ResultAliasCall
            error BoundaryError { NotPositive }
            type Positive: Integer
              check value > 0 rejects BoundaryError.NotPositive
            """);
        var alias = parsed.Declarations.OfType<Trulic.Compiler.Ast.TypeAliasDecl>().Single()
            with { RejectsType = Trulic.Compiler.Ast.TypeRef.Simple("BoundaryError") };
        var module = parsed with
        {
            Declarations = parsed.Declarations
                .Select(declaration => declaration is Trulic.Compiler.Ast.TypeAliasDecl ? alias : declaration)
                .ToList(),
        };

        var plan = ModuleAnalysis.Build(module).AliasCall(
            new Trulic.Compiler.Ast.IdentifierExpr("Positive", alias.Location));

        Assert.NotNull(plan);
        Assert.Equal("Integer", plan.Value.ParameterType.Type.Name);
        Assert.Equal("Result", plan.Value.ResultType.Type.Name);
        Assert.Equal(["Positive", "BoundaryError"],
            plan.Value.ResultType.TypeArguments.Select(argument => argument.Type.Name));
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
}
