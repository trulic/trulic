using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Shared Roslyn metadata references for tests that compile emitted C#.
/// Centralizes the BCL + Trulic.Runtime DLL list so multiple test files
/// don't drift out of sync when a new reference is needed.
/// </summary>
internal static class RoslynReferences
{
    internal static readonly MetadataReference[] Shared = Build();

    /// <summary>
    /// Compilation options that enforce the language's null-free guarantee on
    /// emitted host C# (#416): nullable reference types are enabled, and the
    /// nullable warning band (CS8600–CS8655: possible null deref, null
    /// argument/return, uninitialised non-nullable field, …) is escalated to
    /// <see cref="ReportDiagnostic.Error"/>. Escalating to error is what makes
    /// these fire at all here — the compiler suppresses *warnings* in
    /// <c>&lt;auto-generated/&gt;</c> files (which every emitted file is), but
    /// not errors. So a generated record/shape/function surface that violates
    /// NRT fails the build instead of slipping through silently.
    /// </summary>
    internal static readonly CSharpCompilationOptions NrtStrictOptions =
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithNullableContextOptions(NullableContextOptions.Enable)
            .WithSpecificDiagnosticOptions(NullableWarningsAsErrors());

    private static IEnumerable<KeyValuePair<string, ReportDiagnostic>> NullableWarningsAsErrors() =>
        Enumerable.Range(8600, 56)
            .Select(n => new KeyValuePair<string, ReportDiagnostic>(
                $"CS{n}", ReportDiagnostic.Error));

    private static MetadataReference[] Build()
    {
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dlls = new[]
        {
            typeof(object).Assembly.Location,
            Path.Combine(runtimeDir, "System.Runtime.dll"),
            typeof(System.Numerics.BigInteger).Assembly.Location,
            Path.Combine(runtimeDir, "System.Collections.dll"),
            Path.Combine(runtimeDir, "System.Collections.Immutable.dll"),
            Path.Combine(runtimeDir, "System.Linq.dll"),
            // `TrulicBytes` exposes read-only views (`AsSpan`, `Memory`), so
            // any overload set it takes part in names ReadOnlySpan.
            Path.Combine(runtimeDir, "System.Memory.dll"),
            Path.Combine(runtimeDir, "System.Console.dll"),
            Path.Combine(runtimeDir, "System.Security.Cryptography.dll"),
            Path.Combine(runtimeDir, "System.Text.Encoding.dll"),
            Path.Combine(runtimeDir, "System.Text.Encoding.Extensions.dll"),
            Path.Combine(runtimeDir, "System.Text.Json.dll"),
            Path.Combine(runtimeDir, "netstandard.dll"),
            typeof(Trulic.Runtime.Result).Assembly.Location,
        };
        return dlls
            .Where(File.Exists)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }
}
