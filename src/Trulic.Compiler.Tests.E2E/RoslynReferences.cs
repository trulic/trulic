using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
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
    private static readonly string? JsonReferenceUnification = ExpectedJsonReferenceUnification();

    internal static bool IsUnexpectedDiagnostic(Diagnostic diagnostic) =>
        diagnostic.Severity is DiagnosticSeverity.Error
        || diagnostic.Severity is DiagnosticSeverity.Warning
        && (diagnostic.Id != "CS1701" || JsonReferenceUnification is null
            || !diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains(JsonReferenceUnification, StringComparison.Ordinal));

    private static string? ExpectedJsonReferenceUnification()
    {
        // The SDK resolves this package reference to the framework assembly on .NET 10+.
        // A Roslyn compilation with raw references reports the same unification as a warning.
        var runtime = typeof(Trulic.Runtime.Result).Assembly;
        var framework = typeof(JsonSerializer).Assembly.GetName();
        var package = runtime.GetReferencedAssemblies().SingleOrDefault(name => name.Name == framework.Name);
        return package is { Version.Major: 9 } && framework.Version?.Major >= 10
            ? $"'{package.FullName}' used by '{runtime.GetName().Name}' matches identity '{framework.FullName}' of '{framework.Name}'"
            : null;
    }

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

    // Keeping the assembly name fixed lets Roslyn reuse its ReferenceManager
    // across thousands of test compilations; disabling concurrentBuild avoids
    // thread-pool oversubscription when xUnit runs test classes in parallel.
    private static readonly Lazy<CSharpCompilation> DefaultBase = new(() =>
        CSharpCompilation.Create(
            "TrulicE2ETestAssembly",
            references: Shared,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithConcurrentBuild(false)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<CSharpCompilation> NrtStrictBase = new(() =>
        CSharpCompilation.Create(
            "TrulicE2ETestAssemblyNrt",
            references: Shared,
            options: NrtStrictOptions.WithConcurrentBuild(false)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<CSharpCompilation> HiddenMemberErrorsBase = new(() =>
        CSharpCompilation.Create(
            "TrulicE2ETestAssemblyHiddenMemberErrors",
            references: Shared,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithConcurrentBuild(false)
                .WithSpecificDiagnosticOptions([new("CS0108", ReportDiagnostic.Error), new("CS0114", ReportDiagnostic.Error)])),
        LazyThreadSafetyMode.ExecutionAndPublication);

    internal static CSharpCompilation CreateCompilation(
        IEnumerable<SyntaxTree> trees, bool nrtStrict = false) =>
        (nrtStrict ? NrtStrictBase : DefaultBase).Value.AddSyntaxTrees(trees);

    internal static CSharpCompilation CreateCompilationWithHiddenMemberErrors(
        IEnumerable<SyntaxTree> trees) =>
        HiddenMemberErrorsBase.Value.AddSyntaxTrees(trees);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static T RunInCollectible<T>(MemoryStream peStream, Func<Assembly, T> invoke)
    {
        peStream.Position = 0;
        var alc = new AssemblyLoadContext("TrulicE2E", isCollectible: true);
        try
        {
            return invoke(alc.LoadFromStream(peStream));
        }
        finally
        {
            alc.Unload();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void RunInCollectible(MemoryStream peStream, Action<Assembly> invoke)
    {
        peStream.Position = 0;
        var alc = new AssemblyLoadContext("TrulicE2E", isCollectible: true);
        try
        {
            invoke(alc.LoadFromStream(peStream));
        }
        finally
        {
            alc.Unload();
        }
    }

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
