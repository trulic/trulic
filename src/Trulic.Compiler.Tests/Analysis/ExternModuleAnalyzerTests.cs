using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// ADR-0001: 'extern' declarations are only legal inside modules introduced as
/// 'extern module Foo', which may contain only extern declarations and the
/// supporting error/union types referenced in their signatures.
/// </summary>
public class ExternModuleAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> AnalyzeSource(string source)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze([module]).Diagnostics;
    }

    // =========================================================================
    // Happy paths
    // =========================================================================

    [Fact]
    public void ExternModule_WithOnlyExternsErrorsAndUnions_HasNoExternModuleDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            union HashAlgorithm {
              SHA256
              SHA512
            }

            error EncodingError {
              InvalidHexCharacter(Position: Integer, Character: String)
            }

            extern Sha256(data: Bytes): Bytes
            extern FromHex(text: String): Result<Bytes, EncodingError>
            """);

        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.ExternOutsideExternModule ||
            d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
    }

    [Fact]
    public void NonExternModule_WithoutExterns_HasNoDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            module Test.Plain

            shape Order { Id: String }
            """);

        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.ExternOutsideExternModule ||
            d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
    }

    // =========================================================================
    // Extern outside extern module (TRULIC2039)
    // =========================================================================

    [Fact]
    public void ExternInNonExternModule_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App

            extern Sha256(data: Bytes): Bytes
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternOutsideExternModule);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Sha256", diag.Message);
        Assert.Contains("extern module", diag.Message);
    }

    [Fact]
    public void MultipleExternsInNonExternModule_AllReported()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App

            extern Sha256(data: Bytes): Bytes
            extern Sha512(data: Bytes): Bytes
            extern Md5(data: Bytes): Bytes
            """);

        var externDiags = diagnostics
            .Where(d => d.Code == DiagnosticCodes.ExternOutsideExternModule)
            .ToList();
        Assert.Equal(3, externDiags.Count);
        Assert.Contains(externDiags, d => d.Message.Contains("Sha256"));
        Assert.Contains(externDiags, d => d.Message.Contains("Sha512"));
        Assert.Contains(externDiags, d => d.Message.Contains("Md5"));
    }

    [Fact]
    public void ExternInNonExternModule_LocationPointsAtDeclaration()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App

            extern Sha256(data: Bytes): Bytes
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternOutsideExternModule);
        Assert.True(diag.Location.Line > 0, "Diagnostic must carry a real line number");
        Assert.True(diag.Location.Column > 0, "Diagnostic must carry a real column number");
    }

    // =========================================================================
    // Non-extern member in extern module (TRULIC2040)
    // =========================================================================

    [Fact]
    public void ExternModuleWithPureFunction_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            pure Combine(a: Bytes, b: Bytes): Bytes {
              return a;
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Combine", diag.Message);
        Assert.Contains("pure", diag.Message);
    }

    [Fact]
    public void ExternModuleWithContextualFunction_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            contextual Now(): DateTime
              using [Moment] {
              return Moment;
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
        Assert.Contains("Now", diag.Message);
        Assert.Contains("contextual", diag.Message);
    }

    [Fact]
    public void ExternModuleWithShape_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            shape Order { Id: String }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
        Assert.Contains("Order", diag.Message);
        Assert.Contains("shape", diag.Message);
    }

    [Fact]
    public void ExternModuleWithMultipleViolations_AllReported()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            shape Order { Id: String }

            pure Helper(x: Integer): Integer {
              return x;
            }
            """);

        var violations = diagnostics
            .Where(d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember)
            .ToList();
        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, d => d.Message.Contains("Order"));
        Assert.Contains(violations, d => d.Message.Contains("Helper"));
    }
}
