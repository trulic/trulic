using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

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
        ProjectBoundaries? projects = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var initial = precomputedAnalysis;
        var (current, applied) = SourceRewriteSupport.IterateToFixpoint(sources, s =>
        {
            var reused = initial;
            initial = null;
            return Pass(s, config, paths, configDirectory, projects, reused);
        });
        return [.. current.Select((output, i) => new RewriteResult(applied[i] == 0 ? sources[i] : output, applied[i]))];
    }

    private static List<(string Output, int Applied)> Pass(
        IReadOnlyList<string> sources, Config.TrulicProjectConfig? config, IReadOnlyList<string>? paths, string? configDirectory, ProjectBoundaries? projects, AnalysisResult? precomputedAnalysis)
    {
        AnalysisResult analysis;
        if (precomputedAnalysis is not null)
        {
            analysis = precomputedAnalysis;
        }
        else
        {
            if (SourceRewriteSupport.TryParseAll(sources) is not { } modules)
                return sources.Select(s => (s, 0)).ToList();
            analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects);
        }
        var (indexOf, shared) = SourceRewriteSupport.BuildUniqueModuleIndex(analysis.Modules);
        var sites = sources.Select(_ => new List<(int Line, int Column, string Name)>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.Code != DiagnosticCodes.MemberSpelling || diagnostic.Found is not { } name
                || moduleName is null || shared.Contains(moduleName) || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            sites[index].Add((diagnostic.Location.Line, diagnostic.Location.Column, name));
        }
        return [.. sources.Select((source, i) => sites[i].Count == 0 ? (source, 0) : Apply(source, sites[i]))];
    }

    private static (string Output, int Applied) Apply(string source, IEnumerable<(int Line, int Column, string Name)> sites)
    {
        var tree = SyntaxTree.Parse(source);
        var names = new SortedDictionary<int, SyntaxToken>();
        foreach (var (line, column, name) in sites)
        {
            var at = tree.GetOffset(new SourceLocation(line, column));
            if (at < 0) continue;
            var token = tree.FindToken(at);
            if ((NameAfter(token, at, name) ?? NameBeforeAColon(token, at, name)) is { } found)
                names[found.Span.Start] = found;
        }
        var changes = new List<TextChange>();
        foreach (var token in names.Values)
        {
            var renamed = MemberSpellings.CollectionReplacement(token.Text)
                ?? MemberSpellings.CurrentOf(token.Text) ?? token.Text;
            var end = EmptyArgumentList(token) is { } close ? close.Span.End : token.Span.End;
            if (renamed == token.Text && end == token.Span.End) continue;
            changes.Add(new TextChange(new SourceSpan(token.Span.Start, end - token.Span.Start), renamed));
        }
        return changes.Count == 0 ? (source, 0) : (TextChange.Apply(source, changes), changes.Count);
    }

    /// <summary>The member name at <paramref name="at"/>, or the first one after a dot in the member path
    /// that holds it.</summary>
    private static SyntaxToken? NameAfter(SyntaxToken token, int at, string name)
    {
        if (token.Span.Start == at && token.Text == name) return token;
        if (token.PreviousToken() is { Kind: TokenKind.Dot } dot) token = dot;
        for (SyntaxToken? current = token; current is not null && (current.Kind == TokenKind.Dot || IsWord(current)); current = current.NextToken())
        {
            if (current.Kind != TokenKind.Dot) continue;
            var next = current.NextToken();
            while (next is { Kind: TokenKind.Newline }) next = next.NextToken();
            if (next is not null && next.Text == name) return next;
        }
        return null;
    }

    /// <summary>The field name before the colon of the assignment whose value is at <paramref name="at"/>.</summary>
    private static SyntaxToken? NameBeforeAColon(SyntaxToken token, int at, string name) =>
        token.Span.Start == at && token.PreviousToken() is { Kind: TokenKind.Colon } colon
            && colon.PreviousToken() is { } field && field.Text == name
            ? field
            : null;

    /// <summary>The closing parenthesis of an empty argument list right after <paramref name="name"/>.</summary>
    private static SyntaxToken? EmptyArgumentList(SyntaxToken name) =>
        name.NextToken() is { Kind: TokenKind.LParen } open && open.Span.Start == name.Span.End
            && open.NextToken() is { Kind: TokenKind.RParen } close
            && open.TrailingTrivia.Concat(close.LeadingTrivia).All(t => t.Kind == SyntaxTriviaKind.Whitespace)
            ? close
            : null;

    private static bool IsWord(SyntaxToken token) =>
        token.Text.Length > 0 && token.Text.All(TrulicIdentifier.IsContinue);
}
