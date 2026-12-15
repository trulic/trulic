using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal static class SourceRewriteSupport
{
    internal static List<ModuleDecl>? TryParseAll(IReadOnlyList<string> sources)
    {
        var modules = new List<ModuleDecl>(sources.Count);
        foreach (var source in sources)
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null) return null;
            modules.Add(module);
        }
        return modules;
    }

    internal static (Dictionary<string, int> IndexOf, HashSet<string> Shared) BuildUniqueModuleIndex(
        IReadOnlyList<ModuleDecl> modules)
    {
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var shared = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
        {
            var name = modules[i].Name;
            if (indexOf.ContainsKey(name))
                shared.Add(name);
            else
                indexOf[name] = i;
        }
        return (indexOf, shared);
    }

    internal static (List<string> Current, int[] Applied) IterateToFixpoint(
        IReadOnlyList<string> sources,
        Func<IReadOnlyList<string>, IReadOnlyList<(string Output, int Applied)>> pass)
    {
        var current = sources.ToList();
        var applied = new int[sources.Count];
        while (true)
        {
            var results = pass(current);
            if (results.All(r => r.Applied == 0))
                break;
            for (var i = 0; i < results.Count; i++)
            {
                current[i] = results[i].Output;
                applied[i] += results[i].Applied;
            }
        }
        return (current, applied);
    }
}
