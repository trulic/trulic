using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class MemberSpellingRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var current = sources.ToList();
        var applied = new int[sources.Count];
        while (true)
        {
            var results = Pass(current, config, paths, configDirectory);
            if (results.All(result => result.Applied == 0))
                break;
            for (var i = 0; i < results.Count; i++)
            {
                current[i] = results[i].Output;
                applied[i] += results[i].Applied;
            }
        }
        return [.. current.Select((output, i) => new RewriteResult(applied[i] == 0 ? sources[i] : output, applied[i]))];
    }

    private static List<RewriteResult> Pass(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config,
        IReadOnlyList<string>? paths,
        string? configDirectory)
    {
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();
        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null)
                return unchanged;
            modules.Add(module);
        }

        var analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory);

        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var shared = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < analysis.Modules.Count; i++)
        {
            var name = analysis.Modules[i].Name;
            if (indexOf.ContainsKey(name))
                shared.Add(name);
            else
                indexOf[name] = i;
        }

        var sites = sources.Select(_ => new List<(int Line, int Column, string Name)>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.Code != DiagnosticCodes.MemberSpelling || diagnostic.Found is not { } name
                || moduleName is null || shared.Contains(moduleName)
                || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            sites[index].Add((diagnostic.Location.Line, diagnostic.Location.Column, name));
        }
        return [.. sources.Select((source, i) => Apply(source, sites[i]))];
    }

    private static RewriteResult Apply(string source, IEnumerable<(int Line, int Column, string Name)> sites)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);

        var starts = new SortedSet<int>();
        foreach (var (line, column, name) in sites)
        {
            if (line < 1 || line > lineStarts.Count || column < 1)
                continue;
            var at = lineStarts[line - 1] + column - 1;
            if ((NameAfter(source, at, name) ?? NameBeforeAColon(source, at, name)) is { } start)
                starts.Add(start);
        }

        var builder = new StringBuilder(source);
        var applied = 0;
        foreach (var start in starts.Reverse())
        {
            var word = WordAt(source, start)!;
            var renamed = MemberSpellings.CurrentOf(word) ?? word;
            var parentheses = EmptyArgumentList(source, start + word.Length);
            if (renamed == word && parentheses == 0)
                continue;
            builder.Remove(start, word.Length + parentheses).Insert(start, renamed);
            applied++;
        }
        return applied == 0 ? new RewriteResult(source, 0) : new RewriteResult(builder.ToString(), applied);
    }

    private static int? NameAfter(string source, int from, string name)
    {
        if (WordAt(source, from) == name)
            return from;
        // A column on the space after a dot reads from that dot.
        while (from > 0 && source[from - 1] is ' ' or '\t')
            from--;
        if (from > 0 && source[from - 1] == '.')
            from--;
        for (var at = from; at < source.Length && (IsWordChar(source[at]) || source[at] is '.' or ' ' or '\t'); at++)
        {
            if (source[at] != '.')
                continue;
            var start = at + 1;
            while (start < source.Length && char.IsWhiteSpace(source[start]))
                start++;
            if (WordAt(source, start) == name)
                return start;
        }
        return null;
    }

    private static int? NameBeforeAColon(string source, int at, string name)
    {
        var end = at - 1;
        while (end >= 0 && source[end] is ' ' or '\t')
            end--;
        if (end < 0 || source[end] != ':')
            return null;
        end--;
        while (end >= 0 && source[end] is ' ' or '\t')
            end--;
        var start = end - name.Length + 1;
        return start >= 0 && WordAt(source, start) == name ? start : null;
    }

    private static int EmptyArgumentList(string source, int at)
    {
        if (at >= source.Length || source[at] != '(')
            return 0;
        var close = at + 1;
        while (close < source.Length && source[close] is ' ' or '\t')
            close++;
        return close < source.Length && source[close] == ')' ? close - at + 1 : 0;
    }

    private static string? WordAt(string source, int start)
    {
        if (start < 0 || start >= source.Length || !IsWordChar(source[start])
            || (start > 0 && IsWordChar(source[start - 1])))
            return null;
        var end = start;
        while (end < source.Length && IsWordChar(source[end]))
            end++;
        return source.Substring(start, end - start);
    }

    private static bool IsWordChar(char c) => Syntax.TrulicIdentifier.IsContinue(c);
}
