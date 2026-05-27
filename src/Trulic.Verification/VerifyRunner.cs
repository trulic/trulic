using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

/// <summary>
/// End-to-end runner the <c>compile verify</c> CLI consumes. Reads
/// <c>.trulic</c> files from a directory, runs the full pipeline
/// (parse → semantic analysis → emit → Roslyn compile → manifest load
/// → execute) entirely in process, and returns a
/// <see cref="VerifyRun"/> aggregating compiler diagnostics and
/// per-entry verification results.
/// </summary>
public static class VerifyRunner
{
    /// <summary>
    /// Test-only hook: fired with the collectible <see cref="AssemblyLoadContext"/>
    /// the runner creates per <see cref="RunFiles"/> invocation, before
    /// <c>Unload</c> is called. Lets tests assert IsCollectible and capture
    /// a <see cref="WeakReference"/> to verify GC reclamation.
    /// </summary>
    internal static event Action<AssemblyLoadContext>? __LoadContextCreatedForTests;

    /// <summary>
    /// Runs the full verification pipeline over every <c>.trulic</c>
    /// file recursively found under <paramref name="inputDir"/>.
    /// </summary>
    public static VerifyRun Run(string inputDir, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputDir);

        var files = Directory.GetFiles(inputDir, "*.trulic", SearchOption.AllDirectories);
        return RunFiles(files, cancellationToken);
    }

    /// <summary>
    /// Runs the pipeline on an explicit set of source file paths.
    /// Exposed primarily for tests.
    /// </summary>
    public static VerifyRun RunFiles(
        IReadOnlyList<string> filePaths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var diagnostics = new List<CompilerDiagnostic>();
        var parsedModules = new List<ModuleDecl>();
        var modulePaths = new List<string>();

        // Phase 1: Parse. Track the originating file path alongside each
        // module so the emitter can stamp it on every VerifyEntry —
        // failure renderers, TRX descriptions, and JUnit `file` attrs all
        // depend on this for IDE/CI navigation.
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = File.ReadAllText(path);
            var (module, fileDiagnostics) = TrulicParser.TryParse(source);
            diagnostics.AddRange(fileDiagnostics);
            if (module is not null)
            {
                parsedModules.Add(module);
                modulePaths.Add(path);
            }
        }

        if (HasErrors(diagnostics)) return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 2: Analyze
        var analysis = SemanticAnalyzer.Analyze(parsedModules);
        diagnostics.AddRange(analysis.Diagnostics);
        if (HasErrors(diagnostics)) return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 3: Emit C# (domain + manifests). Materialise into syntax
        // trees so Phase 4 can hand them to Roslyn.
        var sources = EmitAll(parsedModules, modulePaths);

        // Phase 4: Compile in-memory and load the resulting assembly into a
        // collectible AssemblyLoadContext so repeated runs (LSP, watch mode,
        // long-lived hosts) don't accumulate in the default ALC.
        var (assembly, loadContext, compileDiagnostics) = CompileInMemory(sources, cancellationToken);
        diagnostics.AddRange(compileDiagnostics);
        if (assembly is null || loadContext is null || HasErrors(diagnostics))
            return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        __LoadContextCreatedForTests?.Invoke(loadContext);

        IReadOnlyList<VerificationResult> results;
        try
        {
            // Phase 5 + 6: Discover manifest entries and execute. Kept in a
            // NoInlining helper so the JIT doesn't keep loaded-ALC references
            // alive on the RunFiles stack frame past Unload (otherwise the
            // collectible ALC can't actually be reclaimed by GC).
            results = DiscoverAndExecute(assembly, cancellationToken);
        }
        finally
        {
            loadContext.Unload();
        }

        return new VerifyRun(diagnostics, results);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IReadOnlyList<VerificationResult> DiscoverAndExecute(
        Assembly assembly, CancellationToken cancellationToken)
    {
        var entries = ManifestLoader.DiscoverEntries(assembly);
        return VerificationExecutor.Run(entries, cancellationToken);
    }

    private static bool HasErrors(IEnumerable<CompilerDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

    private static List<(string HintName, string SourceText)> EmitAll(
        List<ModuleDecl> modules, List<string> modulePaths)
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
            // Pass the full module set so projection verifies can resolve
            // variants in cross-module event unions (e.g. a projection in
            // module Foo that handles Bar.OrderEvent). The source-file path
            // is stamped onto every VerifyEntry for diagnostic navigation.
            foreach (var emit in ManifestEmitter.Emit(module, modules, sourceFile))
                sources.Add(emit);
        }
        return sources;
    }

    private static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics) CompileInMemory(
        List<(string HintName, string SourceText)> sources,
        CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
            return (null, null, Array.Empty<CompilerDiagnostic>());

        var syntaxTrees = sources
            .Select(s => CSharpSyntaxTree.ParseText(
                s.SourceText, path: s.HintName, cancellationToken: cancellationToken))
            .ToArray();

        var references = BuildReferences();

        var compilation = CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emitResult = compilation.Emit(ms, cancellationToken: cancellationToken);
        if (!emitResult.Success)
        {
            // Preserve the generated source's file (hint name) + line/column
            // so users debugging a generator regression can locate the
            // offending emitted file. The Trulic SourceLocation type only
            // carries line+column, so the hint name is folded into the
            // message text.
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
        // Collectible so repeated runs don't leak into the default ALC.
        // Caller is responsible for calling Unload() once execution finishes.
        var alc = new AssemblyLoadContext(
            name: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            isCollectible: true);
        var assembly = alc.LoadFromStream(ms);
        return (assembly, alc, Array.Empty<CompilerDiagnostic>());
    }

    /// <summary>
    /// Roslyn metadata references needed to compile the source generator's
    /// emitted code. Pulls trusted-platform-assemblies for BCL coverage,
    /// then explicitly adds <c>Trulic.Runtime</c> and a deterministic
    /// fallback reference set when TPA is unavailable (e.g. some hosting
    /// / single-file / native-AOT publishing modes that don't surface it).
    /// </summary>
    private static MetadataReference[] BuildReferences()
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
            // Deterministic fallback — emitted code requires at minimum
            // System.Runtime, netstandard, System.Linq, System.Collections,
            // System.Collections.Immutable. We pull them from the same
            // directory as the BCL's object type (which always exists).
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
        // Trulic.Runtime — emitted code references its types
        list.Add(MetadataReference.CreateFromFile(
            typeof(VerifyEntry).Assembly.Location));
        return list.ToArray();
    }
}
