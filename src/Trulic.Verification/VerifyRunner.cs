using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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

        // Phase 1: Parse
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = File.ReadAllText(path);
            var (module, fileDiagnostics) = TrulicParser.TryParse(source);
            diagnostics.AddRange(fileDiagnostics);
            if (module is not null) parsedModules.Add(module);
        }

        if (HasErrors(diagnostics)) return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 2: Analyze
        var analysis = SemanticAnalyzer.Analyze(parsedModules);
        diagnostics.AddRange(analysis.Diagnostics);
        if (HasErrors(diagnostics)) return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 3: Emit C# (domain + manifests). Materialise into syntax
        // trees so Phase 4 can hand them to Roslyn.
        var sources = EmitAll(parsedModules);

        // Phase 4: Compile in-memory and load the resulting assembly
        var (assembly, compileDiagnostics) = CompileInMemory(sources, cancellationToken);
        diagnostics.AddRange(compileDiagnostics);
        if (assembly is null || HasErrors(diagnostics))
            return new VerifyRun(diagnostics, Array.Empty<VerificationResult>());

        // Phase 5: Discover manifest entries
        var entries = ManifestLoader.DiscoverEntries(assembly);

        // Phase 6: Execute
        var results = VerificationExecutor.Run(entries, cancellationToken);

        return new VerifyRun(diagnostics, results);
    }

    private static bool HasErrors(IEnumerable<CompilerDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

    private static List<(string HintName, string SourceText)> EmitAll(IReadOnlyList<ModuleDecl> modules)
    {
        var sources = new List<(string, string)>();
        var moduleLookup = CSharpEmitter.BuildModuleLookup(modules);
        var eventUnionNames = CSharpEmitter.BuildEventUnionNames(modules);

        foreach (var module in modules)
        {
            foreach (var emit in CSharpEmitter.Emit(module, modules, moduleLookup, eventUnionNames))
                sources.Add(emit);
            foreach (var emit in ManifestEmitter.Emit(module))
                sources.Add(emit);
        }
        return sources;
    }

    private static (Assembly? Assembly, IReadOnlyList<CompilerDiagnostic> Diagnostics) CompileInMemory(
        List<(string HintName, string SourceText)> sources,
        CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
            return (null, Array.Empty<CompilerDiagnostic>());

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
            var compileDiagnostics = emitResult.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => new CompilerDiagnostic(
                    Code: "TRULIC0001",
                    Message: $"Generated C# compilation failed: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}",
                    Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                    Location: new SourceLocation(0, 0)))
                .ToList();
            return (null, compileDiagnostics);
        }

        ms.Seek(0, SeekOrigin.Begin);
        return (Assembly.Load(ms.ToArray()), Array.Empty<CompilerDiagnostic>());
    }

    /// <summary>
    /// Roslyn metadata references needed to compile the source generator's
    /// emitted code. Pulls trusted-platform-assemblies for BCL coverage,
    /// then explicitly adds <c>Trulic.Runtime</c> and the netstandard.dll
    /// surface the emitted types reference.
    /// </summary>
    private static MetadataReference[] BuildReferences()
    {
        var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        var list = new List<MetadataReference>();
        if (!string.IsNullOrEmpty(trusted))
        {
            foreach (var p in trusted!.Split(Path.PathSeparator))
            {
                if (p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    list.Add(MetadataReference.CreateFromFile(p));
            }
        }
        // Trulic.Runtime — emitted code references its types
        list.Add(MetadataReference.CreateFromFile(
            typeof(VerifyEntry).Assembly.Location));
        return list.ToArray();
    }
}
