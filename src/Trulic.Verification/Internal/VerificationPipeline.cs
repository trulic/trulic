using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Internal;

/// <summary>
/// Pipeline primitives shared by <see cref="VerifyRunner"/> (cold one-shot
/// CLI path) and <see cref="IncrementalDriver"/> (warm long-lived LSP
/// session, ADR-0004). Centralises the Roslyn host plumbing — emission,
/// in-memory compilation, collectible <see cref="AssemblyLoadContext"/>
/// loading, metadata-reference discovery — so the two callers stay in
/// lockstep on Roslyn semantics.
/// </summary>
internal static class VerificationPipeline
{
    /// <summary>
    /// Emit C# domain + manifest source for every module. The pairs returned
    /// are <c>(hintName, sourceText)</c> tuples ready to feed into Roslyn.
    /// </summary>
    public static List<(string HintName, string SourceText)> EmitAll(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        var sources = new List<(string, string)>();
        var moduleLookup = CSharpEmitter.BuildModuleLookup(modules);
        var eventUnionNames = CSharpEmitter.BuildEventUnionNames(modules);

        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var sourceFile = modulePaths[i];
            foreach (var emit in CSharpEmitter.Emit(module, modules, moduleLookup, eventUnionNames))
                sources.Add(emit);
            foreach (var emit in ManifestEmitter.Emit(module, modules, sourceFile))
                sources.Add(emit);
        }
        return sources;
    }

    /// <summary>
    /// Build the metadata reference set Roslyn needs to compile the emitted
    /// code. Falls back to a deterministic minimal set if the
    /// <c>TRUSTED_PLATFORM_ASSEMBLIES</c> hint is absent (some single-file /
    /// native-AOT publishing modes).
    /// </summary>
    public static MetadataReference[] BuildReferences()
    {
        var list = new List<MetadataReference>();
        var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        if (!string.IsNullOrEmpty(trusted))
        {
            foreach (var p in trusted!.Split(Path.PathSeparator))
            {
                if (p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    list.Add(MetadataReference.CreateFromFile(p));
            }
        }
        else
        {
            var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            string[] fallbackDlls =
            {
                typeof(object).Assembly.Location,
                Path.Combine(runtimeDir, "System.Runtime.dll"),
                Path.Combine(runtimeDir, "netstandard.dll"),
                Path.Combine(runtimeDir, "System.Linq.dll"),
                Path.Combine(runtimeDir, "System.Collections.dll"),
                Path.Combine(runtimeDir, "System.Collections.Immutable.dll"),
                Path.Combine(runtimeDir, "System.Console.dll"),
            };
            foreach (var p in fallbackDlls)
            {
                if (File.Exists(p))
                    list.Add(MetadataReference.CreateFromFile(p));
            }
        }
        list.Add(MetadataReference.CreateFromFile(typeof(VerifyEntry).Assembly.Location));
        return list.ToArray();
    }

    /// <summary>
    /// Compile <paramref name="sources"/> into an in-memory assembly under a
    /// fresh collectible <see cref="AssemblyLoadContext"/>. Returns the
    /// loaded assembly + its ALC on success, or compilation diagnostics on
    /// failure. The caller owns calling <see cref="AssemblyLoadContext.Unload"/>
    /// on the returned ALC once execution finishes.
    /// </summary>
    public static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics)
        CompileInMemory(
            IReadOnlyList<(string HintName, string SourceText)> sources,
            MetadataReference[] references,
            CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
            return (null, null, Array.Empty<CompilerDiagnostic>());

        var syntaxTrees = sources
            .Select(s => CSharpSyntaxTree.ParseText(
                s.SourceText, path: s.HintName, cancellationToken: cancellationToken))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emitResult = compilation.Emit(ms, cancellationToken: cancellationToken);
        if (!emitResult.Success)
        {
            var compileDiagnostics = emitResult.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d =>
                {
                    var span = d.Location.GetLineSpan();
                    var path = string.IsNullOrEmpty(span.Path) ? "<unknown>" : span.Path;
                    var line = span.StartLinePosition.Line + 1;
                    var col = span.StartLinePosition.Character + 1;
                    return new CompilerDiagnostic(
                        Code: "TRULIC0001",
                        Message: $"Generated C# compilation failed in {path}({line},{col}): {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}",
                        Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        Location: new SourceLocation(line, col));
                })
                .ToList();
            return (null, null, compileDiagnostics);
        }

        ms.Seek(0, SeekOrigin.Begin);
        var alc = new AssemblyLoadContext(
            name: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            isCollectible: true);
        var assembly = alc.LoadFromStream(ms);
        return (assembly, alc, Array.Empty<CompilerDiagnostic>());
    }

    /// <summary>
    /// True if any diagnostic in <paramref name="diagnostics"/> is at
    /// error severity. The two pipelines short-circuit on errors so they
    /// don't try to compile semantically-broken input.
    /// </summary>
    public static bool HasErrors(IEnumerable<CompilerDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
}
