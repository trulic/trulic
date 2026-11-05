using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Shared assertion helpers for "emitted C# must compile" tests: each failure
/// is reported with every Roslyn error and the full generated sources, so a
/// codegen regression is diagnosable straight from the test output.
/// </summary>
[ExcludeFromCodeCoverage(Justification =
    "Compilation-failure reporting: these branches only execute when emitted " +
    "code fails to compile, never in a passing run.")]
internal static class RoslynCompilationAssert
{
    /// <summary>
    /// Asserts that the compilation produces no error diagnostics.
    /// </summary>
    public static void NoErrors(
        CSharpCompilation compilation,
        IEnumerable<(string HintName, string SourceText)> emitted,
        string context)
    {
        using var telemetry = CompilationTelemetry.Begin("RoslynCompilationAssert.NoErrors");
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (errors.Count > 0)
            Fail(errors, emitted, context);
    }

    /// <summary>
    /// Emits the compilation to <paramref name="peStream"/>, failing with full
    /// error and source detail when emission does not succeed.
    /// </summary>
    public static void EmitOrFail(
        CSharpCompilation compilation,
        Stream peStream,
        IEnumerable<(string HintName, string SourceText)> emitted,
        string context)
    {
        using var telemetry = CompilationTelemetry.Begin("RoslynCompilationAssert.EmitOrFail");
        var emitResult = compilation.Emit(peStream);
        if (emitResult.Success)
            return;

        var errors = emitResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Fail(errors, emitted, context);
    }

    private static void Fail(
        IReadOnlyList<Diagnostic> errors,
        IEnumerable<(string HintName, string SourceText)> emitted,
        string context)
    {
        var detail = string.Join(Environment.NewLine,
            errors.Select(d => $"  {d.Location}: {d.GetMessage()}"));
        var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
            emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
        Assert.Fail($"{context}:\n{detail}\n\nGenerated sources:\n{sources}");
    }
}
