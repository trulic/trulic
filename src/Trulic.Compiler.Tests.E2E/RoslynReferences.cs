using Microsoft.CodeAnalysis;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Shared Roslyn metadata references for tests that compile emitted C#.
/// Centralizes the BCL + Trulic.Runtime DLL list so multiple test files
/// don't drift out of sync when a new reference is needed.
/// </summary>
internal static class RoslynReferences
{
    internal static readonly MetadataReference[] Shared = Build();

    private static MetadataReference[] Build()
    {
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dlls = new[]
        {
            typeof(object).Assembly.Location,
            Path.Combine(runtimeDir, "System.Runtime.dll"),
            Path.Combine(runtimeDir, "System.Collections.dll"),
            Path.Combine(runtimeDir, "System.Collections.Immutable.dll"),
            Path.Combine(runtimeDir, "System.Linq.dll"),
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
