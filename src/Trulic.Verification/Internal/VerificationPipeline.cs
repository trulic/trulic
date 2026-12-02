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
    /// <paramref name="config"/> carries the project's <c>namespace_prefix</c>
    /// (#306) so domain code, manifests, and any bundled extern impls agree
    /// on emit namespaces.
    /// </summary>
    public static List<(string HintName, string SourceText)> EmitAll(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null)
    {
        // Delegate to the shared orchestration so this path and the
        // source generator can never drift (#234). Materialise the
        // sequence — callers append extern-impl sources to the returned list.
        // The .trulic source paths (#344/#345 source mapping) flow into the
        // emitters via EmitProject.
        return new List<(string HintName, string SourceText)>(
            CodeGenPipeline.EmitProject(modules, modulePaths, config));
    }

    /// <summary>
    /// <see cref="EmitAll(IReadOnlyList{ModuleDecl}, IReadOnlyList{string}, Trulic.Compiler.Config.TrulicProjectConfig?)"/>,
    /// additionally surfacing the emission-time branch table source-level
    /// coverage joins against each entry's recorded branch path.
    /// </summary>
    public static List<(string HintName, string SourceText)> EmitAll(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        return CodeGenPipeline.EmitProject(modules, modulePaths, config, out branchTables);
    }

    /// <summary>
    /// Normalize a module path — either a local filesystem path or a
    /// <c>file://</c> URI from the LSP — to an absolute filesystem path.
    /// </summary>
    public static string ResolveSourcePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile)
            return Path.GetFullPath(uri.LocalPath);
        return Path.GetFullPath(path);
    }

    /// <summary>
    /// Read the host C# implementation file(s) bound to every <c>extern
    /// module</c> via its <c>impl "…"</c> clause (ADR-0005), resolved relative
    /// to the declaring <c>.trulic</c>. The returned sources are appended to
    /// <see cref="EmitAll"/>'s output so the bodies compile together with the
    /// emitted partial declarations; <paramref name="implHintNames"/> records
    /// which trees the purity gate must scope to. A clause naming a file that
    /// does not exist yields a TRULIC3012 diagnostic.
    /// </summary>
    public static List<(string HintName, string SourceText)> CollectExternImplSources(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        out IReadOnlyList<CompilerDiagnostic> diagnostics,
        out IReadOnlySet<string> implHintNames) =>
        CollectExternImplSources(modules, modulePaths, out diagnostics, out implHintNames, out _);

    public static List<(string HintName, string SourceText)> CollectExternImplSources(
        IReadOnlyList<ModuleDecl> modules,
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
                // The impl path must be relative and stay under the declaring
                // .trulic's directory. Reject a rooted path up front: even one
                // that happens to point inside the tree makes verification depend
                // on a machine-local checkout location, and `Path.Combine` would
                // silently discard baseDir for it. A `../` escape is caught by the
                // IsUnder check below.
                if (Path.IsPathRooted(rel))
                {
                    diags.Add(new CompilerDiagnostic(
                        DiagnosticCodes.ExternImplFileNotFound,
                        $"extern module '{module.Name}' binds implementation '{rel}', " +
                        "but absolute paths are not allowed. " +
                        "The 'impl' path must be relative to the declaring .trulic file.",
                        Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        module.Location));
                    continue;
                }

                var full = Path.GetFullPath(Path.Combine(baseDir, rel));

                // A `../` escape would bind machine-local files outside the
                // checked-in library source, making verification non-portable.
                if (!IsUnder(baseDir, full))
                {
                    diags.Add(new CompilerDiagnostic(
                        DiagnosticCodes.ExternImplFileNotFound,
                        $"extern module '{module.Name}' binds implementation '{rel}', " +
                        "but that path resolves outside the declaring .trulic file's directory. " +
                        "The 'impl' path must be relative and stay within the library source tree.",
                        Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        module.Location));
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
                        module.Location));
                    continue;
                }

                // The lexical check above is on the path as written; a symlink
                // under the module dir can still point outside it, and
                // File.ReadAllText would follow it. Resolve the final link
                // target and re-check so a symlink can't escape the source tree.
                var resolved = ResolveFinalTarget(full);
                if (!IsUnder(baseDir, resolved))
                {
                    diags.Add(new CompilerDiagnostic(
                        DiagnosticCodes.ExternImplFileNotFound,
                        $"extern module '{module.Name}' binds implementation '{rel}', " +
                        "but it resolves (via a symbolic link) to a target outside the " +
                        "declaring .trulic file's directory.",
                        Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                        module.Location));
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
                        module.Location));
                }
            }
        }

        diagnostics = diags;
        implHintNames = hints;
        implStamps = stamps;
        return sources;
    }

    /// <summary>
    /// Resolve a file path through any symbolic links to its final physical
    /// target (absolute, normalized). Returns <paramref name="fullPath"/>
    /// unchanged when it is not a link or cannot be resolved.
    /// </summary>
    private static string ResolveFinalTarget(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target is null ? fullPath : Path.GetFullPath(target.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return fullPath;
        }
    }

    /// <summary>
    /// True if <paramref name="fullPath"/> is <paramref name="baseDir"/> itself
    /// or a descendant of it. Both are already absolute+normalized; the trailing
    /// separator prevents a sibling like <c>/a/bc</c> from matching base
    /// <c>/a/b</c>. Comparison case-sensitivity follows the host OS: ordinal on
    /// case-sensitive filesystems (Linux) so a case-variant sibling
    /// (<c>/repo/library</c> vs <c>/repo/Library</c>) is correctly a different
    /// directory; case-insensitive on Windows/macOS where it is the same
    /// directory (and an ordinal compare would falsely reject legitimate impls,
    /// e.g. a <c>C:</c> vs <c>c:</c> drive-letter mismatch).
    /// </summary>
    private static bool IsUnder(string baseDir, string fullPath)
    {
        var root = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var candidate = fullPath + Path.DirectorySeparatorChar;
        var caseInsensitive =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        return candidate.StartsWith(root,
            caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// The platform metadata, read once for the process. The trusted platform
    /// assembly list is fixed for the life of the process and a
    /// <see cref="MetadataReference"/> is immutable, so one read serves every
    /// verification run.
    /// </summary>
    private static readonly Lazy<MetadataReference[]> CachedReferences =
        new(ReadReferences, LazyThreadSafetyMode.ExecutionAndPublication);

    // Roslyn shares its reference manager only while the assembly name stays
    // fixed. Loaded outputs remain isolated by their collectible contexts.
    private static readonly Lazy<CSharpCompilation> ReferenceCompilation = new(() =>
        CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            references: CachedReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Build the metadata reference set Roslyn needs to compile the emitted
    /// code. Each caller gets its own array over the shared metadata, so a
    /// caller that writes to the array it holds cannot reach another caller.
    /// </summary>
    public static MetadataReference[] BuildReferences() =>
        (MetadataReference[])CachedReferences.Value.Clone();

    /// <summary>
    /// Read every trusted platform assembly. Falls back to a deterministic
    /// minimal set if the <c>TRUSTED_PLATFORM_ASSEMBLIES</c> hint is absent
    /// (some single-file / native-AOT publishing modes).
    /// </summary>
    private static MetadataReference[] ReadReferences()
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
            typeof(System.Numerics.BigInteger).Assembly.Location,
                Path.Combine(runtimeDir, "netstandard.dll"),
                Path.Combine(runtimeDir, "System.Linq.dll"),
                Path.Combine(runtimeDir, "System.Collections.dll"),
                Path.Combine(runtimeDir, "System.Collections.Immutable.dll"),
                Path.Combine(runtimeDir, "System.Memory.dll"),
                Path.Combine(runtimeDir, "System.Console.dll"),
                // Extern impls (e.g. stdlib Security/Encoding) lean on these;
                // keep the fallback set in step with the normal TPA path so
                // `trulic compile` doesn't fail with TRULIC0001 in single-file /
                // native-AOT hosts. Missing files are skipped by File.Exists.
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
            CancellationToken cancellationToken,
            IReadOnlySet<string>? purityScopeHintNames = null,
            bool concurrentBuild = true)
    {
        if (sources.Count == 0)
            return (null, null, Array.Empty<CompilerDiagnostic>());

        var syntaxTrees = sources
            .Select(s => CSharpSyntaxTree.ParseText(
                s.SourceText, path: s.HintName, cancellationToken: cancellationToken))
            .ToArray();

        var compilation = CreateCompilation(syntaxTrees, references);
        if (!concurrentBuild || syntaxTrees.Length < 16)
            compilation = compilation.WithOptions(compilation.Options.WithConcurrentBuild(false));
        return EmitAndLoad(compilation, syntaxTrees, cancellationToken, purityScopeHintNames);
    }

    internal static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics)
        EmitAndLoad(
            CSharpCompilation compilation,
            IEnumerable<SyntaxTree> syntaxTrees,
            CancellationToken cancellationToken,
            IReadOnlySet<string>? purityScopeHintNames = null)
    {
        var diagnostics = new List<CompilerDiagnostic>();

        // ADR-0005 purity gate — runs over the host-authored extern impl trees
        // before execution. A violation is a hard, non-suppressible failure
        // (TRULIC3011): we do not load or run an impure domain.
        if (purityScopeHintNames is { Count: > 0 })
        {
            var implTrees = syntaxTrees.Where(t => purityScopeHintNames.Contains(t.FilePath));
            diagnostics.AddRange(Purity.PurityGate.Analyze(compilation, implTrees, cancellationToken));
        }

        using var ms = new MemoryStream();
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
                        Location: new SourceLocation(line, col));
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
        IEnumerable<SyntaxTree> syntaxTrees, MetadataReference[] references)
    {
        if (CachedReferences.IsValueCreated)
        {
            var shared = CachedReferences.Value;
            if (references.Length == shared.Length)
            {
                var matches = true;
                for (var index = 0; index < shared.Length; index++)
                {
                    if (!ReferenceEquals(references[index], shared[index]))
                    {
                        matches = false;
                        break;
                    }
                }
                if (matches)
                    return ReferenceCompilation.Value.AddSyntaxTrees(syntaxTrees);
            }
        }

        return CSharpCompilation.Create(
            assemblyName: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    /// <summary>
    /// True if any diagnostic in <paramref name="diagnostics"/> is at
    /// error severity. The two pipelines short-circuit on errors so they
    /// don't try to compile semantically-broken input.
    /// </summary>
    public static bool HasErrors(IEnumerable<CompilerDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

    /// <summary>
    /// Whether <paramref name="diagnostics"/> stop a run: true when one is
    /// an error that the severity <paramref name="config"/>'s
    /// <c>diagnostics</c> overrides give it leaves an error
    /// (<see cref="Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride"/>).
    /// A gate on what runs reads this, not <see cref="HasErrors"/>: an error
    /// the system lowered or turned off does not stop evaluation, where a
    /// raw gate ran nothing and the build passed over a wrong row (#1276).
    /// A warning the system raises to an error does not stop a run either:
    /// what stops a run is what stopped it before, less what the system
    /// lowered. With no config this is <see cref="HasErrors"/>. Whether the
    /// build accepts the program is the other question,
    /// <see cref="TheBuildRejects(IEnumerable{CompilerDiagnostic}, Trulic.Compiler.Config.TrulicProjectConfig?)"/>.
    /// </summary>
    public static bool StopTheRun(
        IEnumerable<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        diagnostics.Any(d => StopsTheRun(d, config));

    /// <summary>
    /// Whether <paramref name="diagnostic"/> alone stops a run under
    /// <paramref name="config"/>
    /// (<see cref="StopTheRun(IEnumerable{CompilerDiagnostic}, Trulic.Compiler.Config.TrulicProjectConfig?)"/>).
    /// </summary>
    public static bool StopsTheRun(
        CompilerDiagnostic diagnostic, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
        && TheBuildRejects(diagnostic, config);

    /// <summary>
    /// Whether the build rejects a program with <paramref name="diagnostics"/>:
    /// true when one is an error at the severity <paramref name="config"/>
    /// gives it, a warning the system raises to an error included. This is
    /// how <c>trulic compile</c> counts the errors that fail it, so a caller
    /// that asks whether the build would accept a program reads this, not
    /// <see cref="StopTheRun(IEnumerable{CompilerDiagnostic}, Trulic.Compiler.Config.TrulicProjectConfig?)"/>
    /// (#1276 pass 8, N17). With no config this is <see cref="HasErrors"/>.
    /// </summary>
    public static bool TheBuildRejects(
        IEnumerable<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        diagnostics.Any(d => TheBuildRejects(d, config));

    /// <summary>
    /// Whether the build rejects a program for <paramref name="diagnostic"/>
    /// alone under <paramref name="config"/>
    /// (<see cref="TheBuildRejects(IEnumerable{CompilerDiagnostic}, Trulic.Compiler.Config.TrulicProjectConfig?)"/>).
    /// </summary>
    public static bool TheBuildRejects(
        CompilerDiagnostic diagnostic, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        config is null
            ? diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
            : Trulic.Compiler.Config.TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out var configured)
                && configured.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error;
}
