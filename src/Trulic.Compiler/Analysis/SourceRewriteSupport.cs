using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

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

    internal static List<int> LineStarts(string source)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);
        return lineStarts;
    }

    internal static int OffsetOf(string source, SourceLocation location)
    {
        if (location.Line < 1 || location.Column < 1) return -1;
        var line = 1;
        var offset = 0;
        while (line < location.Line && offset < source.Length)
        {
            if (source[offset++] == '\n') line++;
        }
        var result = offset + location.Column - 1;
        return line == location.Line && result <= source.Length ? result : -1;
    }

    internal static string? WordAt(string source, int start)
    {
        if (start < 0 || start >= source.Length || !TrulicIdentifier.IsContinue(source[start])
            || (start > 0 && TrulicIdentifier.IsContinue(source[start - 1])))
            return null;
        var end = start;
        while (end < source.Length && TrulicIdentifier.IsContinue(source[end]))
            end++;
        return source.Substring(start, end - start);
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
