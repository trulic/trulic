using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Boundary;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.CodeGen;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Internal;

internal static class VerificationPipeline
{
    public static List<(string HintName, string SourceText)> EmitAll(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null)
    {
        return new List<(string HintName, string SourceText)>(
            CodeGenPipeline.EmitProject(modules, modulePaths, config));
    }

    public static List<(string HintName, string SourceText)> EmitAll(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        Trulic.Compiler.Analysis.ModuleAnalysisSet? precomputedAnalyses = null)
    {
        return CodeGenPipeline.EmitProject(modules, modulePaths, config, computeLogicHashes: true, out branchTables, precomputedAnalyses);
    }

    public static string ResolveSourcePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile)
            return Path.GetFullPath(uri.LocalPath);
        return Path.GetFullPath(path);
    }

    public static List<(string HintName, string SourceText)> CollectExternImplSources(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        out IReadOnlyList<CompilerDiagnostic> diagnostics,
        out IReadOnlySet<string> implHintNames) =>
        CollectExternImplSources(modules, modulePaths, out diagnostics, out implHintNames, out _);

    public static List<(string HintName, string SourceText)> CollectExternImplSources(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        out IReadOnlyList<CompilerDiagnostic> diagnostics,
        out IReadOnlySet<string> implHintNames,
        out IReadOnlyDictionary<string, string> implStamps)
    {
        var sources = new List<(string, string)>();
        var diags = new List<CompilerDiagnostic>();
        var hints = new HashSet<string>(StringComparer.Ordinal);
        var stamps = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (module.ImplPaths.Count == 0) continue;

            var baseDir = Path.GetDirectoryName(ResolveSourcePath(modulePaths[i])) ?? ".";
            foreach (var rel in module.ImplPaths)
            {
                if (!ExternImplPaths.TryResolveContained(modulePaths[i], rel, out var full, out _, out var failure))
                {
                    diags.Add(ExternImplPaths.FailureDiagnostic(module, modulePaths[i], rel, failure));
                    continue;
                }

                if (!File.Exists(full))
                {
                    diags.Add(new CompilerDiagnostic(
                        DiagnosticCodes.ExternImplFileNotFound,
                        $"extern module '{module.Name}' binds implementation '{rel}', " +
                        $"but no such file was found (looked in '{baseDir}'). " +
                        "The 'impl' path is resolved relative to the declaring .trulic file.",
                        Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        module.Location)
                    {
                        SourceFile = modulePaths[i],
                    });
                    continue;
                }

                if (!hints.Add(full)) continue;
                try
                {
                    var bytes = File.ReadAllBytes(full);
                    stamps[full] = Trulic.Verification.Mutation.HostSourceStamps.HashBytes(bytes);
                    using var reader = new StreamReader(
                        new MemoryStream(bytes),
                        System.Text.Encoding.UTF8,
                        detectEncodingFromByteOrderMarks: true);
                    sources.Add((full, reader.ReadToEnd()));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    diags.Add(new CompilerDiagnostic(
                        DiagnosticCodes.ExternImplFileNotFound,
                        $"extern module '{module.Name}' binds implementation '{rel}', " +
                        $"but the file could not be read: {ex.Message}",
                        Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        module.Location)
                    {
                        SourceFile = modulePaths[i],
                    });
                }
            }
        }

        diagnostics = diags;
        implHintNames = hints;
        implStamps = stamps;
        return sources;
    }

    private static readonly Lazy<MetadataReference[]> CachedReferences =
        new(ReadReferences, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<MetadataReference[]> PureCachedReferences =
        new(ReadPureReferences, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<CSharpCompilation> ReferenceCompilation = new(() =>
        CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            references: CachedReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<CSharpCompilation> PureReferenceCompilation = new(() =>
        CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            references: PureCachedReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly HashSet<string> PureAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System.Private.CoreLib.dll",
        "System.Runtime.dll",
        "System.Runtime.Extensions.dll",
        "System.Runtime.Numerics.dll",
        "netstandard.dll",
        "mscorlib.dll",
        "System.Collections.dll",
        "System.Collections.Immutable.dll",
        "System.Linq.dll",
        "System.Memory.dll",
        "System.Text.RegularExpressions.dll",
        "System.Text.Json.dll",
        "System.Text.Encodings.Web.dll",
        "System.Text.Encoding.dll",
        "System.Text.Encoding.Extensions.dll",
        "System.Globalization.dll",
        "System.Console.dll",
        "System.Security.Cryptography.dll",
        "System.ComponentModel.dll",
        "System.ComponentModel.Primitives.dll",
        "System.ObjectModel.dll",
        "System.Threading.dll",
        "System.Private.Uri.dll",
        "Trulic.Runtime.dll",
        "Trulic.Verification.Execution.dll",
    };

    private static bool IsExcludedHostAssembly(string fileName) =>
        fileName.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("Spectre.", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("Mono.Cecil", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("Microsoft.Z3", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("BenchmarkDotNet", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("Microsoft.TestPlatform", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("Microsoft.VisualStudio.", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("Trulic.Compiler.dll", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("Trulic.Lsp.dll", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("Trulic.Verification.dll", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("Trulic.SourceGenerator.dll", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("Trulic.Analyzers.dll", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("trulic.dll", StringComparison.OrdinalIgnoreCase);

    public static MetadataReference[] BuildReferences() =>
        (MetadataReference[])CachedReferences.Value.Clone();

    internal static MetadataReference[] BuildReferences(bool includeAllBcl) =>
        includeAllBcl
            ? (MetadataReference[])CachedReferences.Value.Clone()
            : (MetadataReference[])PureCachedReferences.Value.Clone();

    private static MetadataReference[] ReadPureReferences()
    {
        var list = new List<MetadataReference>(PureAssemblyNames.Count + 2);
        var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        var verifyExecPath = typeof(VerifyEntry).Assembly.Location;
        var hasVerifyExec = false;
        if (!string.IsNullOrEmpty(trusted))
        {
            foreach (var p in trusted!.Split(Path.PathSeparator))
            {
                if (!p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;
                var fileName = Path.GetFileName(p);
                if (PureAssemblyNames.Contains(fileName))
                {
                    list.Add(MetadataReference.CreateFromFile(p));
                    if (string.Equals(p, verifyExecPath, StringComparison.OrdinalIgnoreCase))
                        hasVerifyExec = true;
                }
            }
        }
        else
        {
            return ReadReferences();
        }
        if (!hasVerifyExec && !string.IsNullOrEmpty(verifyExecPath))
            list.Add(MetadataReference.CreateFromFile(verifyExecPath));
        return list.ToArray();
    }

    private static MetadataReference[] ReadReferences()
    {
        var list = new List<MetadataReference>();
        var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        var verifyExecPath = typeof(VerifyEntry).Assembly.Location;
        var hasVerifyExec = false;
        if (!string.IsNullOrEmpty(trusted))
        {
            foreach (var p in trusted!.Split(Path.PathSeparator))
            {
                if (!p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsExcludedHostAssembly(Path.GetFileName(p)))
                    continue;
                list.Add(MetadataReference.CreateFromFile(p));
                if (string.Equals(p, verifyExecPath, StringComparison.OrdinalIgnoreCase))
                    hasVerifyExec = true;
            }
        }
        else
        {
            var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            string[] fallbackDlls =
            {
                typeof(object).Assembly.Location,
                Path.Combine(runtimeDir, "System.Runtime.dll"),
                typeof(System.Numerics.BigInteger).Assembly.Location,
                Path.Combine(runtimeDir, "netstandard.dll"),
                Path.Combine(runtimeDir, "System.Linq.dll"),
                Path.Combine(runtimeDir, "System.Collections.dll"),
                Path.Combine(runtimeDir, "System.Collections.Immutable.dll"),
                Path.Combine(runtimeDir, "System.Memory.dll"),
                Path.Combine(runtimeDir, "System.Console.dll"),
                Path.Combine(runtimeDir, "System.Security.Cryptography.dll"),
                Path.Combine(runtimeDir, "System.Text.Encoding.dll"),
                Path.Combine(runtimeDir, "System.Text.Encoding.Extensions.dll"),
            };
            foreach (var p in fallbackDlls)
            {
                if (File.Exists(p))
                    list.Add(MetadataReference.CreateFromFile(p));
            }
        }
        if (!hasVerifyExec && !string.IsNullOrEmpty(verifyExecPath))
            list.Add(MetadataReference.CreateFromFile(verifyExecPath));
        return list.ToArray();
    }

    public static IReadOnlyList<CompilerDiagnostic> ValidateExternImplTrees(
        IEnumerable<SyntaxTree> implTrees,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        CancellationToken cancellationToken)
    {
        var declared = ExternImplPaths.CollectDeclaredTargets(modules, modulePaths);
        var diagnostics = new List<CompilerDiagnostic>();
        foreach (var tree in implTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(tree.FilePath))
                continue;
            var canonical = ProjectFolders.CanonicalOrParent(tree.FilePath);
            if (declared.TryGetValue(canonical, out var targets))
            {
                diagnostics.AddRange(LibraryBoundary.ValidateExternImplTree(tree, targets, cancellationToken));
            }
            else
            {
                diagnostics.Add(new CompilerDiagnostic(
                    DiagnosticCodes.ExternImplUnrelatedDeclaration,
                    $"[{Path.GetFileName(tree.FilePath)}] Extern implementation file does not resolve to any declared extern module target.",
                    Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                    new SourceLocation(1, 1))
                {
                    SourceFile = tree.FilePath,
                });
            }
        }
        return diagnostics;
    }

    public static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics)
        CompileInMemory(
            IReadOnlyList<(string HintName, string SourceText)> sources,
            MetadataReference[] references,
            CancellationToken cancellationToken,
            IReadOnlySet<string>? purityScopeHintNames = null,
            bool concurrentBuild = true,
            IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>>? implTargets = null)
    {
        if (sources.Count == 0)
            return (null, null, Array.Empty<CompilerDiagnostic>());

        SyntaxTree[] syntaxTrees;
        if (sources.Count >= 4)
        {
            syntaxTrees = new SyntaxTree[sources.Count];
            System.Threading.Tasks.Parallel.For(
                0, sources.Count,
                new System.Threading.Tasks.ParallelOptions { CancellationToken = cancellationToken },
                i =>
                {
                    var s = sources[i];
                    syntaxTrees[i] = CSharpSyntaxTree.ParseText(s.SourceText, path: s.HintName, cancellationToken: cancellationToken);
                });
        }
        else
        {
            syntaxTrees = sources
                .Select(s => CSharpSyntaxTree.ParseText(
                    s.SourceText, path: s.HintName, cancellationToken: cancellationToken))
                .ToArray();
        }

        return CompileTreesInMemory(syntaxTrees, references, cancellationToken, purityScopeHintNames, concurrentBuild, implTargets);
    }

    public static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics)
        CompileTreesInMemory(
            SyntaxTree[] syntaxTrees,
            MetadataReference[] references,
            CancellationToken cancellationToken,
            IReadOnlySet<string>? purityScopeHintNames = null,
            bool concurrentBuild = true,
            IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>>? implTargets = null)
    {
        if (syntaxTrees.Length == 0)
            return (null, null, Array.Empty<CompilerDiagnostic>());

        var compilation = CreateCompilation(syntaxTrees, references, pureOnly: purityScopeHintNames is null or { Count: 0 });
        if (!concurrentBuild || syntaxTrees.Length < 16)
            compilation = compilation.WithOptions(compilation.Options.WithConcurrentBuild(false));
        return EmitAndLoad(compilation, syntaxTrees, cancellationToken, purityScopeHintNames, implTargets);
    }

    internal static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics)
        EmitAndLoad(
            CSharpCompilation compilation,
            IEnumerable<SyntaxTree> syntaxTrees,
            CancellationToken cancellationToken,
            IReadOnlySet<string>? purityScopeHintNames = null,
            IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>>? implTargets = null)
    {
        var diagnostics = new List<CompilerDiagnostic>();

        if (purityScopeHintNames is { Count: > 0 })
        {
            var implTrees = syntaxTrees.Where(t => purityScopeHintNames.Contains(t.FilePath)).ToList();
            if (implTargets is not null)
            {
                foreach (var tree in implTrees)
                {
                    if (string.IsNullOrEmpty(tree.FilePath))
                        continue;
                    var canonical = ProjectFolders.CanonicalOrParent(tree.FilePath);
                    if (implTargets.TryGetValue(canonical, out var targets))
                    {
                        diagnostics.AddRange(LibraryBoundary.ValidateExternImplTree(tree, targets, cancellationToken));
                    }
                    else
                    {
                        diagnostics.Add(new CompilerDiagnostic(
                            DiagnosticCodes.ExternImplUnrelatedDeclaration,
                            $"[{Path.GetFileName(tree.FilePath)}] Extern implementation file does not resolve to any declared extern module target.",
                            Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                            new SourceLocation(1, 1))
                        {
                            SourceFile = tree.FilePath,
                        });
                    }
                }
            }
            diagnostics.AddRange(Purity.PurityGate.Analyze(compilation, implTrees, cancellationToken));
        }

        using var ms = new MemoryStream();
        VerificationWork.Current.Value?.Count("emit");
        var emitResult = compilation.Emit(ms, cancellationToken: cancellationToken);
        if (!emitResult.Success)
        {
            diagnostics.AddRange(emitResult.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d =>
                {
                    var span = d.Location.GetLineSpan();
                    var path = string.IsNullOrEmpty(span.Path) ? "<unknown>" : span.Path;
                    var line = span.StartLinePosition.Line + 1;
                    var col = span.StartLinePosition.Character + 1;
                    return new CompilerDiagnostic(
                        Code: Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratedCodeCompileFailure,
                        Message: $"Generated C# compilation failed in {path}({line},{col}): {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}",
                        Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        Location: new SourceLocation(line, col))
                    {
                        SourceFile = string.IsNullOrEmpty(span.Path) ? null : span.Path,
                    };
                }));
        }

        if (HasErrors(diagnostics))
            return (null, null, diagnostics);

        ms.Seek(0, SeekOrigin.Begin);
        var alc = new AssemblyLoadContext(
            name: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            isCollectible: true);
        var assembly = alc.LoadFromStream(ms);
        return (assembly, alc, diagnostics);
    }

    internal static CSharpCompilation CreateCompilation(
        IEnumerable<SyntaxTree> syntaxTrees, MetadataReference[] references, bool pureOnly = false)
    {
        if (PureCachedReferences.IsValueCreated && SameReferences(references, PureCachedReferences.Value))
            return PureReferenceCompilation.Value.AddSyntaxTrees(syntaxTrees);

        if (CachedReferences.IsValueCreated && SameReferences(references, CachedReferences.Value))
            return (pureOnly ? PureReferenceCompilation.Value : ReferenceCompilation.Value).AddSyntaxTrees(syntaxTrees);

        return CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static bool SameReferences(MetadataReference[] left, MetadataReference[] right)
    {
        if (left.Length != right.Length) return false;
        for (var index = 0; index < right.Length; index++)
            if (!ReferenceEquals(left[index], right[index]))
                return false;
        return true;
    }

    public static bool HasErrors(IEnumerable<CompilerDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

    public static bool StopTheRun(
        IEnumerable<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        diagnostics.Any(d => StopsTheRun(d, config));

    public static bool StopsTheRun(
        CompilerDiagnostic diagnostic, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
        && TheBuildRejects(diagnostic, config);

    public static bool TheBuildRejects(
        IEnumerable<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        diagnostics.Any(d => TheBuildRejects(d, config));

    public static bool TheBuildRejects(
        CompilerDiagnostic diagnostic, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        config is null
            ? diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            : Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out var configured)
                && configured.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error;
}
