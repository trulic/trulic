using System.IO;
using System.Text.RegularExpressions;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Config;

/// <summary>The C# namespace and functions class a declared extern module's <c>impl</c> file may extend.</summary>
public sealed record ExternImplTarget(string ModuleName, string EmitNamespace, string FunctionsClassName);

/// <summary>Single owner of resolving <c>extern module ... impl "..."</c> paths within the declaring module's
/// directory (ADR-0005, ADR-0055).</summary>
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

            AddTargets(map, module.Name, module.ImplPaths, modulePaths[i]);
        }

        return ToReadOnly(map);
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
        string moduleName,
        IReadOnlyList<string> implPaths,
        string moduleSourcePath)
    {
        var emitNamespace = EmitNamespaceResolver.Resolve(moduleName, isExtern: true, config: null);
        var functionsClass = EmittedTypeNames.FunctionsClass(moduleName);
        var target = new ExternImplTarget(moduleName, emitNamespace, functionsClass);

        foreach (var rel in implPaths)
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
