using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>forall</c> binding that states no type and names no parameter takes
/// its type from its uses in the rows and the <c>where</c> clause (#1241,
/// D12): a row input at a parameter, an argument of a call, the other
/// operand of <c>==</c>. The binding is one hole across every row of its
/// block, so uses at two types in two rows are one error at the binding
/// that names both sites, and a binding nothing pins is TRULIC3009, which
/// names the annotation to write.
/// </summary>
public class ForallBindingInferenceE2ETests
{
    private static (List<Diagnostic> Errors, ModuleAnalysis Analysis) Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var analysis = ModuleAnalysis.Build(result.Modules.Single(), result.Modules);
        return ([.. result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)], analysis);
    }

    private static string? BindingType(ModuleAnalysis analysis, string name) =>
        analysis.Typed.TypeOf(analysis.Module.Declarations.OfType<FunctionDecl>()
            .SelectMany(f => f.ForallBlocks).SelectMany(b => b.Bindings).First(b => b.Name == name))?.Type.Format();

    [Fact]
    public void ABindingItsRowsUse_TakesTheTypeTheyGive()
    {
        var (errors, analysis) = Analyze("""
            module Test.Forall
            pure Twice(n: Integer): Integer
              verify "one" { (1) == 2 }
              verify "doubling adds" forall (k) where k > 0 {
                (k) == k + k
              }
            {
              return n + n;
            }
            pure Same(a: String, b: String): Boolean
              verify "same" { ("a", "a") == true }
              verify "a text is itself" forall (other) {
                (other, other) == true
              }
            {
              return a == b;
            }
            """);
        Assert.Empty(errors);
        Assert.Equal("Integer", BindingType(analysis, "k"));
        Assert.Equal("String", BindingType(analysis, "other"));
    }

    [Fact]
    public void UsesAtTwoTypesInTwoRows_AreOneErrorThatNamesBoth()
    {
        var (errors, _) = Analyze("""
            module Test.Forall
            pure Pick(n: Integer, s: String): Integer
              verify "one" { (1, "a") == 1 }
              verify "any" forall (z) {
                (z, "a") == 1
                (1, z) == 1
              }
            {
              return n;
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal(
            "`z` is used as `Integer` at 5:6 and as `String` at 6:9, which are not one type. State it: `forall (z: …)`",
            error.Message);
        Assert.Equal((4, 24), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ABindingNothingPins_NamesTheAnnotationToWrite()
    {
        var (errors, _) = Analyze("""
            module Test.Forall
            pure One(n: Integer): Integer
              verify "one" { (1) == 1 }
              verify "any" forall (z) where z > 0 {
                (1) == 1
              }
            {
              return n;
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.ForallBindingUnresolved, error.Code);
        Assert.EndsWith("Write `z: …` in the `forall` list", error.Message, StringComparison.Ordinal);
    }
}
