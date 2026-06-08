using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Full-pipeline coverage for TRULIC2050 (#340): a block-bodied match arm in
/// expression position is rejected by semantic analysis (so it never reaches the
/// emitter's fail-closed throw), while a statement-position match with block arms
/// — the valid pattern — emits C# that compiles.
/// </summary>
public class ExpressionPositionMatchE2ETests
{
    [Fact]
    public void BlockArmInExpressionPosition_FailsSemanticAnalysis()
    {
        var module = TrulicParser.Parse("""
            module Test.Pipeline
            pure Fn(x: Integer): Boolean
            {
              return (match x {
                1 => { true; }
                _ => { false; }
              }) == true;
            }
            """);

        var diagnostics = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics;

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.NonExpressionMatchArm
            && d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void StatementPositionMatch_WithBlockArms_AnalysesCleanAndCompiles()
    {
        var source = """
            module Test.Pipeline
            pure Fn(x: Integer): Integer
            {
              match x {
                1 => { return 10; }
                _ => { return 20; }
              };
            }
            """;
        var module = TrulicParser.Parse(source);

        // The valid placement must not draw TRULIC2050 (other, orthogonal
        // contract diagnostics like missing-verification are not this test's
        // concern — what matters is that the arm placement is accepted and the
        // emitter does not hit its fail-closed throw).
        var diagnostics = Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExpressionMatchArm);

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        RoslynCompilationAssert.NoErrors(compilation, emitted,
            "Statement-position match emitted code has compilation errors");
    }
}
