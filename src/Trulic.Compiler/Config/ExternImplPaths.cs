using System.IO;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Config;

/// <summary>The C# namespace and functions class a declared extern module's <c>impl</c> file may extend.</summary>
public sealed record ExternImplTarget(string ModuleName, string EmitNamespace, string FunctionsClassName);

/// <summary>Resolves <c>extern module ... impl "..."</c> paths within the declaring module's directory
/// (ADR-0005, ADR-0055).</summary>
public static class ExternImplPaths
{
    public static IReadOnlyDictionary<string, IReadOnlyList<ExternImplTarget>> CollectDeclaredTargets(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config)
    {
        var map = new Dictionary<string, List<ExternImplTarget>>(ProjectFolders.Comparer);
        for (var i = 0; i < modules.Count && i < modulePaths.Count; i++)
        {
            var module = modules[i];
            if (!module.IsExtern || module.ImplPaths.Count == 0)
                continue;

            var sourcePath = ResolveSourcePath(modulePaths[i]);
            var baseDir = Path.GetDirectoryName(sourcePath) ?? ".";
            var canonicalBaseDir = ProjectFolders.CanonicalOrParent(baseDir);
            var emitNamespace = EmitNamespaceResolver.Resolve(module.Name, module.IsExtern, config);
            var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
            var target = new ExternImplTarget(module.Name, emitNamespace, functionsClass);

            foreach (var rel in module.ImplPaths)
            {
                if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel))
                    continue;

                string full;
                try
                {
                    full = Path.GetFullPath(Path.Combine(baseDir, rel));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (!ProjectFolders.IsAtOrBelow(baseDir, full) || ProjectFolders.SamePath(baseDir, full))
                    continue;

                var canonical = ProjectFolders.CanonicalOrParent(full);
                if (!ProjectFolders.IsAtOrBelow(canonicalBaseDir, canonical) || ProjectFolders.SamePath(canonicalBaseDir, canonical))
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

        return map.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<ExternImplTarget>)kv.Value,
            ProjectFolders.Comparer);
    }

    private static string ResolveSourcePath(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile)
            return Path.GetFullPath(uri.LocalPath);
        return Path.GetFullPath(path);
    }
}
