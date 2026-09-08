using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The executing twin of
/// <c>probes/979-labelled-check-with-parenthesised-condition</c>. The probe
/// classifies the program; this class reads what the label reaches once the
/// program runs.
/// <para>
/// A label is not a runtime value — no emitted message carries it — so the
/// observable is the pair the label really feeds: the condition GUARDS the
/// alias at run time, and the label ANCHORS the check in the generated
/// documentation. A parse that dropped the label lost both at once.
/// </para>
/// </summary>
public class LabelledCheckParenthesizedConditionTests
{
    private const string Source = """
        module Test.Labelled

        error AgeError {
          InvalidAge
        }

        type Age: Integer
          check "at-least-18" (value >= 18) rejects AgeError.InvalidAge
        """;

    [Fact]
    public void TheParenthesizedCondition_GuardsTheAlias_AtRunTime()
    {
        var validate = CompileAlias().GetMethod("Validate", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(validate);

        Assert.True((bool)validate!.Invoke(null, [20L])!);
        Assert.False((bool)validate.Invoke(null, [17L])!);
    }

    /// <summary>
    /// The whole check object, read out of the artifact rather than matched in
    /// its text. Every field is asserted, so the label reaching the anchor is
    /// stated beside the condition it labels — and the positional anchor an
    /// unlabelled check falls back to (<c>#/types/Age/check/0</c>) cannot be
    /// present alongside it, because there is exactly one object to read.
    /// </summary>
    [Fact]
    public void TheLabel_AnchorsTheCheck_InTheGeneratedDocumentation()
    {
        var module = TrulicParser.Parse(Source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        AssertAnalysisClean(analysis);

        using var artifact = JsonDocument.Parse(
            DocumentationJsonEmitter.Emit([module], analysis, omitTimestamp: true));

        var alias = Assert.Single(
            artifact.RootElement.GetProperty("modules").EnumerateArray()
                .SelectMany(m => m.GetProperty("types").EnumerateArray()),
            t => t.GetProperty("name").GetString() == "Age");

        var check = Assert.Single(alias.GetProperty("checks").EnumerateArray());
        Assert.Equal("at-least-18", check.GetProperty("label").GetString());
        Assert.Equal("#/types/Age/check/at-least-18", check.GetProperty("anchor").GetString());
        Assert.Equal("value >= 18", check.GetProperty("condition").GetString());
        Assert.Equal("AgeError.InvalidAge", check.GetProperty("rejects").GetString());
        Assert.False(check.TryGetProperty("because", out _));
    }

    private static Type CompileAlias()
    {
        var module = TrulicParser.Parse(Source);
        AssertAnalysisClean(SemanticAnalyzer.Analyze([module]));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "LabelledCheck_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        var type = Assembly.Load(peStream.ToArray()).GetType("Test.Labelled.Age");
        Assert.NotNull(type);
        return type!;
    }

    private static void AssertAnalysisClean(AnalysisResult analysis)
    {
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors:\n"
            + string.Join(Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));
    }
}
