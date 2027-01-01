using System.IO;
using System.Text.RegularExpressions;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Config;

/// <summary>The C# namespace and functions class a declared extern module's <c>impl</c> file may extend.</summary>
public sealed record ExternImplTarget(string ModuleName, string EmitNamespace, string FunctionsClassName, Visibility Visibility);

/// <summary>A C# file behind an <c>impl</c> clause.</summary>
/// <param name="Path">The path that the module writes.</param>
/// <param name="Digest">The digest of the text, or null when the build cannot see the file.</param>
public sealed record ImplFile(string Module, string Path, string? Digest);

/// <summary>Single owner of resolving <c>extern module ... impl "..."</c> paths within the declaring module's
/// directory (ADR-0005, ADR-0058).</summary>
public static class ExternImplPaths
{
    private static readonly Regex RawExternImplHeader = new(
        @"(?m)^\s*extern\s+module\s+(?<name>[A-Za-z_][A-Za-z0-9_.]*)\s+impl\s+(?<paths>(?:""[^""\r\n]+""(?:\s*,\s*""[^""\r\n]+"")*))",
        RegexOptions.Compiled);

    private static readonly Regex QuotedLiteral = new(@"""([^""\r\n]+)""", RegexOptions.Compiled);

    public static IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>> CollectDeclaredTargets(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths)
    {
        var map = new Dictionary<string, List<ExternImplTarget>>(ProjectFolders.Comparer);
        for (var i = 0; i < modules.Count && i < modulePaths.Count; i++)
        {
            var module = modules[i];
            if (!module.IsExtern || module.ImplPaths.Count == 0)
                continue;

            AddTargets(map, module, modulePaths[i]);
        }

        return ToReadOnly(map);
    }

    /// <summary>The C# files that the modules bind.</summary>
    /// <param name="textDigest">The <see cref="Digest.OfText"/> of a file of a module, whose last argument is its canonical path.</param>
    public static IReadOnlyList<ImplFile> FilesOf(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Func<string, string, string, string?> textDigest)
    {
        var files = new List<ImplFile>();
        for (var i = 0; i < modules.Count && i < modulePaths.Count; i++)
        {
            if (!modules[i].IsExtern)
                continue;
            foreach (var rel in modules[i].ImplPaths)
            {
                files.Add(new(modules[i].Name, rel,
                    TryResolveContained(modulePaths[i], rel, out _, out var canonical, out _) ? textDigest(modules[i].Name, rel, canonical) : null));
            }
        }
        return files;
    }

    /// <summary>The digest of the files, or null when there are none.</summary>
    public static string? DigestOf(IReadOnlyList<ImplFile> files) => files.Count == 0 ? null
        : Digest.OfParts(files.Select(file => $"{file.Module}\n{file.Path}\n{file.Digest}").OrderBy(file => file, StringComparer.Ordinal));

    /// <summary>One <c>TRULIC3012</c> error per <c>impl</c> path that does not resolve inside its declaring module's
    /// directory. <c>dotnet build</c> and <c>trulic compile</c> both report these, in both layouts.</summary>
    public static IReadOnlyList<Diagnostic> ResolutionFailures(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths)
    {
        var diagnostics = new List<Diagnostic>();
        for (var i = 0; i < modules.Count && i < modulePaths.Count; i++)
        {
            var module = modules[i];
            if (!module.IsExtern)
                continue;
            foreach (var rel in module.ImplPaths)
            {
                if (!TryResolveContained(modulePaths[i], rel, out _, out _, out var failure))
                    diagnostics.Add(FailureDiagnostic(module, modulePaths[i], rel, failure));
            }
        }
        return diagnostics;
    }

    public static Diagnostic FailureDiagnostic(ParsedModule module, string modulePath, string rel, ResolveFailure failure)
    {
        var message = failure switch
        {
            ResolveFailure.RootedPath =>
                $"extern module '{module.Name}' binds implementation '{rel}', but absolute paths are not allowed. " +
                "The 'impl' path must be relative to the declaring .trulic file.",
            ResolveFailure.SymlinkOutsideDirectory =>
                $"extern module '{module.Name}' binds implementation '{rel}', but it resolves (via a symbolic link) " +
                "to a target outside the declaring .trulic file's directory.",
            _ =>
                $"extern module '{module.Name}' binds implementation '{rel}', but that path resolves outside the " +
                "declaring .trulic file's directory. The 'impl' path must be relative and stay within the library source tree.",
        };
        return new Diagnostic(DiagnosticCodes.ExternImplFileNotFound, message, DiagnosticSeverity.Error, module.Location)
        {
            SourceFile = modulePath,
        };
    }

    /// <summary>Extracts canonical <c>impl</c> paths from unparsed <c>.trulic</c> source text so a syntax error in
    /// one file does not suppress <c>TRULIC4024</c> on unrelated C# files or false-positive on that file's own
    /// declared <c>impl</c>.</summary>
    public static IReadOnlyCollection<string> CollectRawHeaderImplPaths(
        IEnumerable<(string Path, string? Content)> unparsedSources)
    {
        var paths = new HashSet<string>(ProjectFolders.Comparer);
        foreach (var (sourcePath, content) in unparsedSources)
        {
            if (string.IsNullOrEmpty(content))
                continue;
            var match = RawExternImplHeader.Match(content!);
            if (!match.Success)
                continue;
            var impls = QuotedLiteral.Matches(match.Groups["paths"].Value)
                .Cast<Match>()
                .Select(m => m.Groups[1].Value)
                .ToList();
            foreach (var rel in impls)
            {
                if (TryResolveContained(sourcePath, rel, out _, out var canonical, out _))
                    paths.Add(canonical);
            }
        }
        return paths;
    }

    public enum ResolveFailure
    {
        None,
        RootedPath,
        OutsideDirectory,
        SymlinkOutsideDirectory,
    }

    /// <summary>Resolves one <c>impl</c> path relative to <paramref name="moduleSourcePath"/>, refusing absolute paths,
    /// lexical directory traversal, and symlinked files or parent directories escaping the declaring directory.</summary>
    public static bool TryResolveContained(
        string moduleSourcePath,
        string relativeImplPath,
        out string fullPath,
        out string canonicalPath,
        out ResolveFailure failure)
    {
        fullPath = string.Empty;
        canonicalPath = string.Empty;
        failure = ResolveFailure.None;

        var resolvedSource = ResolveSourcePath(moduleSourcePath);
        var baseDir = Path.GetDirectoryName(resolvedSource) ?? ".";
        var canonicalBaseDir = ProjectFolders.CanonicalOrParent(baseDir);

        if (string.IsNullOrWhiteSpace(relativeImplPath) || Path.IsPathRooted(relativeImplPath))
        {
            failure = ResolveFailure.RootedPath;
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(Path.Combine(baseDir, relativeImplPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            failure = ResolveFailure.OutsideDirectory;
            return false;
        }

        if (!ProjectFolders.IsAtOrBelow(baseDir, fullPath) || ProjectFolders.SamePath(baseDir, fullPath))
        {
            failure = ResolveFailure.OutsideDirectory;
            return false;
        }

        canonicalPath = ProjectFolders.CanonicalOrParent(fullPath);
        if (!ProjectFolders.IsAtOrBelow(canonicalBaseDir, canonicalPath) || ProjectFolders.SamePath(canonicalBaseDir, canonicalPath))
        {
            failure = ResolveFailure.SymlinkOutsideDirectory;
            return false;
        }

        return true;
    }

    private static void AddTargets(
        Dictionary<string, List<ExternImplTarget>> map,
        ParsedModule module,
        string moduleSourcePath)
    {
        var moduleName = module.Name;
        var emitNamespace = EmitNamespaceResolver.Resolve(moduleName, isExtern: true, config: null);
        var functionsClass = EmittedTypeNames.FunctionsClass(moduleName);
        var target = new ExternImplTarget(moduleName, emitNamespace, functionsClass, FunctionSurface.ClassVisibility(module));

        foreach (var rel in module.ImplPaths)
        {
            if (!TryResolveContained(moduleSourcePath, rel, out _, out var canonical, out _))
                continue;

            if (!map.TryGetValue(canonical, out var list))
            {
                list = [];
                map[canonical] = list;
            }
            if (!list.Contains(target))
                list.Add(target);
        }
    }

    private static Dictionary<string, IReadOnlyList<ExternImplTarget>> ToReadOnly(
        Dictionary<string, List<ExternImplTarget>> map) =>
        map.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<ExternImplTarget>)kv.Value,
            ProjectFolders.Comparer);

    private static string ResolveSourcePath(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile)
            return Path.GetFullPath(uri.LocalPath);
        return Path.GetFullPath(path);
    }
}
