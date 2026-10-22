using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> rename for a foreign spelling that has one
/// (ADR-0038, #1246): <c>DateTime</c> → <c>LocalDateTime</c>. The width
/// spellings get no fix, because the bound a <c>check</c> clause states is
/// the author's (<see cref="ForeignTypeSpellings.FixedSpelling"/>).
/// <para>
/// The sites are the analyzer's, not a token heuristic's: a rename lands
/// exactly where semantic analysis of the whole system reports
/// <see cref="DiagnosticCodes.ForeignTypeSpelling"/>, which is a type
/// reference that resolves to nothing and a literal constructor head that
/// names no binding in scope, function, variant or type
/// (<c>TypeChecker.CheckTypeRef</c>,
/// <c>UndefinedReferenceAnalyzer.CheckCallTarget</c>). A parameter, a
/// lambda parameter or an arm binding named <c>DateTime</c>, and every use
/// of it, is therefore left alone, and so is a field or a member path.
/// </para>
/// <para>
/// A system that declares the name anywhere owns it: a type, a function, a
/// union or error variant, an enum member. Analysis would still report a
/// type position beside a variant of that name, so the rename declines for
/// the whole system then (<see cref="DeclaredFixableNames"/>). It declines
/// too when a source does not parse, because the declarations it holds are
/// unknown.
/// </para>
/// <para>
/// The edit is surgical over the original text, so formatting and comments
/// stay, and it is made only where the text at the reported location is the
/// spelling itself.
/// </para>
/// </summary>
public static class ForeignSpellingRewriter
{
    /// <summary>The outcome of one source: the rewritten text, or the input
    /// unchanged when nothing applied.</summary>
    public sealed record RewriteResult(string Output, int Applied);

    /// <summary>The rename over a system of one module.</summary>
    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    /// <summary>
    /// The rename over a whole system, one result per source in order.
    /// <paramref name="config"/>, <paramref name="paths"/> and
    /// <paramref name="configDirectory"/> are the analysis inputs a system
    /// build passes (module identity in folder mode).
    /// </summary>
    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();

        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null)
                return unchanged;
            modules.Add(module);
        }

        var declared = DeclaredFixableNames(modules);
        var analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory);

        // Module identity → source index. A name two sources share cannot be
        // attributed, so neither is edited.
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

        var edits = sources.Select(_ => new SortedSet<(int Line, int Column)>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.Code != DiagnosticCodes.ForeignTypeSpelling
                || moduleName is null || shared.Contains(moduleName)
                || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            edits[index].Add((diagnostic.Location.Line, diagnostic.Location.Column));
        }

        var results = new List<RewriteResult>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
            results.Add(Apply(sources[i], edits[i], declared));
        return results;
    }

    /// <summary>The foreign spellings with a fix that a declaration in
    /// <paramref name="modules"/> names: a type, a function, a union or error
    /// variant, or an enum member.</summary>
    public static ISet<string> DeclaredFixableNames(IEnumerable<ModuleDecl> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in modules.SelectMany(m => m.Declarations))
        {
            foreach (var name in NamesDeclaredBy(declaration))
            {
                if (ForeignTypeSpellings.FixedSpelling(name) is not null)
                    names.Add(name);
            }
        }
        return names;
    }

    private static IEnumerable<string> NamesDeclaredBy(AstNode declaration) => declaration switch
    {
        UnionDecl u => u.Variants.Select(v => v.Name).Prepend(u.Name),
        ErrorDecl e => e.Variants.Select(v => v.Name).Prepend(e.Name),
        EnumDecl en => en.Members.Select(m => m.Name).Prepend(en.Name),
        FunctionDecl f => [f.Name],
        ShapeDecl s => [s.Name],
        EntityDecl en => [en.Name],
        TraitDecl t => [t.Name],
        TypeAliasDecl a => [a.Name],
        TagDecl t => [t.Name],
        ProjectionDecl p => [p.Name],
        _ => [],
    };

    private static RewriteResult Apply(
        string source, IEnumerable<(int Line, int Column)> sites, ISet<string> declared)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);

        var builder = new StringBuilder(source);
        var applied = 0;
        foreach (var (line, column) in sites.Reverse())
        {
            if (line < 1 || line > lineStarts.Count || column < 1)
                continue;
            var start = lineStarts[line - 1] + column - 1;
            var word = WordAt(source, start);
            if (word is null || declared.Contains(word)
                || ForeignTypeSpellings.FixedSpelling(word) is not { } fixedName)
                continue;
            builder.Remove(start, word.Length).Insert(start, fixedName);
            applied++;
        }
        return applied == 0 ? new RewriteResult(source, 0) : new RewriteResult(builder.ToString(), applied);
    }

    /// <summary>The identifier that starts at <paramref name="start"/>, or
    /// null when none does there.</summary>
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

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
