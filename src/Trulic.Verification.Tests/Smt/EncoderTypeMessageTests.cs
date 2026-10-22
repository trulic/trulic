using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public sealed class EncoderTypeMessageTests : IDisposable
{
    private static readonly SourceLocation Loc = new(1, 1);
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), "trulic-encoder-message-" + Guid.NewGuid().ToString("N"));

    public EncoderTypeMessageTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void ArithmeticOperandMessage_UsesTheTrulicTypeName()
    {
        using var context = new Context();
        var encoder = new SmtExprEncoder(context);
        var expression = new BinaryExpr(
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            "+",
            new LiteralExpr(LiteralKind.Integer, "1", Loc),
            Loc);

        var error = Assert.Throws<EncoderUnknownException>(
            () => encoder.Encode(expression, new Dictionary<string, Expr>()));

        Assert.Equal("expected arithmetic operand, got Boolean", error.Message);
    }

    [Fact]
    public void BooleanOperandMessage_UsesTheTrulicTypeName()
    {
        using var context = new Context();
        var encoder = new SmtExprEncoder(context);
        var expression = new BinaryExpr(
            new LiteralExpr(LiteralKind.Integer, "1", Loc),
            "&&",
            new LiteralExpr(LiteralKind.Boolean, "true", Loc),
            Loc);

        var error = Assert.Throws<EncoderUnknownException>(
            () => encoder.Encode(expression, new Dictionary<string, Expr>()));

        Assert.Equal("expected boolean operand, got Integer", error.Message);
    }

    /// <summary>
    /// Arithmetic over two lists never reaches the encoder: analysis refuses
    /// it (#1103), so the proof is not run.
    /// </summary>
    [Fact]
    public void ListArithmetic_IsRefusedBeforeTheProof()
    {
        var analysis = Analyze(Source("+"));

        var refusal = Assert.Single(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, refusal.Code);
        Assert.Equal(
            "`List<Integer> + List<Integer>` is not an operation this language defines. "
            + "`+` takes scalar operands, and `List<Integer>` is not one.",
            refusal.Message);
    }

    [Theory]
    [InlineData("&&", "expected boolean operand, got List")]
    public void ListResults_ReportTheProductionDiagnosticInTrulicVocabulary(
        string @operator,
        string encoderMessage)
    {
        var source = Source(@operator);
        var analysis = Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        File.WriteAllText(Path.Combine(_tempDir, "module.trulic"), source);
        var run = VerifyRunner.Run(_tempDir);

        var expectedDiagnostic =
            $"Forall claim 'operand type' on `Test.EncoderType.Keep` undischarged: encoder could not translate construct: {encoderMessage}";
        Assert.Collection(
            run.Diagnostics,
            d =>
            {
                Assert.Equal(DiagnosticCodes.ProofUndischarged, d.Code);
                Assert.Equal(expectedDiagnostic, d.Message);
                Assert.Equal(DiagnosticSeverity.Error, d.Severity);
                Assert.Equal(new SourceLocation(5, 3), d.Location);
                Assert.Equal(1, d.Length);
            });

        Assert.Collection(
            run.Results,
            result =>
            {
                Assert.Equal("Keep_happy", result.EntryName);
                Assert.Equal(VerificationState.Verified, result.State);
                Assert.Null(result.Reason);
                Assert.Null(result.Message);
            },
            result =>
            {
                Assert.Equal("forall_Keep_operand_type", result.EntryName);
                Assert.Equal(VerificationState.Unverified, result.State);
                Assert.Equal(VerificationFailureReason.EncoderError, result.Reason);
                Assert.Equal("encoder could not translate construct: " + encoderMessage, result.Message);
            });
    }

    private static AnalysisResult Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);

    private static string Source(string @operator) => $$"""
        module Test.EncoderType

        pure Keep(xs: List<Integer>): Integer
          verify "happy" { ([1]) == 1 }
          verify "operand type" forall (xs) where xs.take(1) {{@operator}} xs.drop(1) {
            (xs) == 1
          }
        {
          return 1;
        }
        """;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
