using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
        string? configDirectory = null,
        ProjectBoundaries? projects = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var (current, applied) = SourceRewriteSupport.IterateToFixpoint(sources, s => Pass(s, config, paths, configDirectory, projects));
        return [.. current.Select((output, i) => new RewriteResult(applied[i] == 0 ? sources[i] : output, applied[i]))];
    }

    private static List<(string Output, int Applied)> Pass(
        IReadOnlyList<string> sources, Config.TrulicProjectConfig? config, IReadOnlyList<string>? paths, string? configDirectory, ProjectBoundaries? projects)
    {
        if (SourceRewriteSupport.TryParseAll(sources) is not { } modules)
            return sources.Select(s => (s, 0)).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects);
        var (indexOf, shared) = SourceRewriteSupport.BuildUniqueModuleIndex(analysis.Modules);
        var sites = sources.Select(_ => new List<(int Line, int Column, string Name)>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.Code != DiagnosticCodes.MemberSpelling || diagnostic.Found is not { } name
                || moduleName is null || shared.Contains(moduleName) || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            sites[index].Add((diagnostic.Location.Line, diagnostic.Location.Column, name));
        }
        return [.. sources.Select((source, i) => Apply(source, sites[i]))];
    }

    private static (string Output, int Applied) Apply(string source, IEnumerable<(int Line, int Column, string Name)> sites)
    {
        var lineStarts = SourceRewriteSupport.LineStarts(source);
        var starts = new SortedSet<int>();
        foreach (var (line, column, name) in sites)
        {
            if (line < 1 || line > lineStarts.Count || column < 1) continue;
            var at = lineStarts[line - 1] + column - 1;
            if ((NameAfter(source, at, name) ?? NameBeforeAColon(source, at, name)) is { } start)
                starts.Add(start);
        }
        var builder = new StringBuilder(source);
        var applied = 0;
        foreach (var start in starts.Reverse())
        {
            var word = SourceRewriteSupport.WordAt(source, start)!;
            var renamed = MemberSpellings.CurrentOf(word) ?? word;
            var parentheses = EmptyArgumentList(source, start + word.Length);
            if (renamed == word && parentheses == 0) continue;
            builder.Remove(start, word.Length + parentheses).Insert(start, renamed);
            applied++;
        }
        return applied == 0 ? (source, 0) : (builder.ToString(), applied);
    }

    private static int? NameAfter(string source, int from, string name)
    {
        if (SourceRewriteSupport.WordAt(source, from) == name) return from;
        while (from > 0 && source[from - 1] is ' ' or '\t') from--;
        if (from > 0 && source[from - 1] == '.') from--;
        for (var at = from; at < source.Length && (TrulicIdentifier.IsContinue(source[at]) || source[at] is '.' or ' ' or '\t'); at++)
        {
            if (source[at] != '.') continue;
            var start = at + 1;
            while (start < source.Length && char.IsWhiteSpace(source[start])) start++;
            if (SourceRewriteSupport.WordAt(source, start) == name) return start;
        }
        return null;
    }

    private static int? NameBeforeAColon(string source, int at, string name)
    {
        var end = at - 1;
        while (end >= 0 && source[end] is ' ' or '\t') end--;
        if (end < 0 || source[end] != ':') return null;
        end--;
        while (end >= 0 && source[end] is ' ' or '\t') end--;
        var start = end - name.Length + 1;
        return start >= 0 && SourceRewriteSupport.WordAt(source, start) == name ? start : null;
    }

    private static int EmptyArgumentList(string source, int at)
    {
        if (at >= source.Length || source[at] != '(') return 0;
        var close = at + 1;
        while (close < source.Length && source[close] is ' ' or '\t') close++;
        return close < source.Length && source[close] == ')' ? close - at + 1 : 0;
    }
}
