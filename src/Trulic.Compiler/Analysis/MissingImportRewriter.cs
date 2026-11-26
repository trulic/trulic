using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> rewrite, and the editor's quick fix, for a name that
/// one other module declares and this module does not import (#1365): the
/// import that brings it in. A name the module's selective import of that
/// module leaves out joins that import's list; otherwise a new
/// <c>import M { Name }</c> line follows the module's imports.
/// <para>
/// The names are the analyzer's (<see cref="Diagnostic.MissingImport"/>), so
/// a name several modules declare, which carries none, is left for the author
/// to choose. A name an import already lists is never added again, so a name
/// that stays undefined for another reason ends the rewrite.
/// </para>
/// </summary>
public static class MissingImportRewriter
{
    /// <summary>The outcome of one source: the rewritten text, or the input
    /// unchanged when nothing applied.</summary>
    public sealed record RewriteResult(string Output, int Applied);

    /// <summary>One insertion into a source, at a 1-based line and column.</summary>
    public sealed record Insertion(int Line, int Column, string Text);

    /// <summary>
    /// The rewrite over a whole system, one result per source in order.
    /// <paramref name="config"/>, <paramref name="paths"/> and
    /// <paramref name="configDirectory"/> are the analysis inputs a system
    /// build passes (module identity in folder mode). It runs until a pass adds
    /// nothing, since an import can bring in a type whose own use then names
    /// another; each pass adds a listed name the imports lacked, so it ends.
    /// </summary>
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

    /// <summary>
    /// The insertions that bring <paramref name="missing"/> into the module
    /// <paramref name="source"/> holds, or none when it does not parse. A name
    /// an import of its module already lists is skipped.
    /// </summary>
    public static IReadOnlyList<Insertion> Plan(string source, IEnumerable<MissingImport> missing)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return [];
        var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return [];

        var insertions = new List<Insertion>();
        var lines = new List<string>();
        foreach (var target in missing.GroupBy(m => m.Module, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var imports = module.Imports.Where(import => import.ModulePath == target.Key).ToList();
            var names = target.Select(m => m.Name)
                .Where(name => !imports.Any(import => import.TypeList.Contains(name)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            if (names.Count == 0)
                continue;
            if (imports.FirstOrDefault(import => import.TypeList.Count > 0) is { } listed
                && LastListed(lex.Tokens, listed) is { } last)
                insertions.Add(new Insertion(last.EndLine, last.EndColumn, ", " + string.Join(", ", names)));
            else
                lines.Add($"import {target.Key} {{ {string.Join(", ", names)} }}");
        }
        if (lines.Count > 0)
        {
            var after = module.Imports.Count > 0
                ? ImportEnd(lex.Tokens, module.Imports[^1])
                : HeaderEnd(lex.Tokens);
            if (after is { } end)
                insertions.Add(new Insertion(end.Line, end.Column,
                    (module.Imports.Count > 0 ? "\n" : "\n\n") + string.Join("\n", lines)));
        }
        return insertions;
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

        var missing = sources.Select(_ => new List<MissingImport>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.MissingImport is not { } import
                || moduleName is null || shared.Contains(moduleName)
                || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            missing[index].Add(import);
        }
        return [.. sources.Select((source, i) => Apply(source, Plan(source, missing[i])))];
    }

    private static RewriteResult Apply(string source, IReadOnlyList<Insertion> insertions)
    {
        if (insertions.Count == 0)
            return new RewriteResult(source, 0);
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);
        var builder = new StringBuilder(source);
        foreach (var insertion in insertions
            .Select(insertion => (At: Math.Min(source.Length, lineStarts[insertion.Line - 1] + insertion.Column - 1), insertion.Text))
            .OrderByDescending(insertion => insertion.At))
            builder.Insert(insertion.At, insertion.Text);
        return new RewriteResult(builder.ToString(), insertions.Count);
    }

    /// <summary>The closing brace of <paramref name="import"/>'s list.</summary>
    private static Token? ListClose(IReadOnlyList<Token> tokens, ImportDecl import)
    {
        var at = IndexAt(tokens, import.Location);
        if (at < 0) return null;
        for (var i = at + 1; i < tokens.Count && tokens[i].Kind != TokenKind.Import; i++)
            if (tokens[i].Kind == TokenKind.RBrace)
                return tokens[i];
        return null;
    }

    /// <summary>The last name in <paramref name="import"/>'s list.</summary>
    private static Token? LastListed(IReadOnlyList<Token> tokens, ImportDecl import)
    {
        var at = IndexAt(tokens, import.Location);
        if (at < 0) return null;
        Token? last = null;
        for (var i = at + 1; i < tokens.Count && tokens[i].Kind != TokenKind.Import; i++)
        {
            if (tokens[i].Kind == TokenKind.RBrace)
                return last;
            if (tokens[i].Kind is TokenKind.TypeIdentifier or TokenKind.Identifier)
                last = tokens[i];
        }
        return null;
    }

    /// <summary>Where <paramref name="import"/> ends: one past its last token.</summary>
    private static (int Line, int Column)? ImportEnd(IReadOnlyList<Token> tokens, ImportDecl import)
    {
        var at = IndexAt(tokens, import.Location);
        if (at < 0) return null;
        if (import.TypeList.Count > 0 && ListClose(tokens, import) is { } close)
            return (close.EndLine, close.EndColumn);
        var last = tokens[at];
        for (var i = at + 1; i < tokens.Count
            && tokens[i].Kind is TokenKind.Identifier or TokenKind.TypeIdentifier or TokenKind.Dot or TokenKind.As; i++)
            last = tokens[i];
        return (last.EndLine, last.EndColumn);
    }

    /// <summary>Where the line that opens the module ends.</summary>
    private static (int Line, int Column)? HeaderEnd(IReadOnlyList<Token> tokens)
    {
        var at = -1;
        for (var i = 0; i < tokens.Count; i++)
            if (tokens[i].Kind == TokenKind.Module) { at = i; break; }
        if (at < 0) return null;
        var last = tokens[at];
        for (var i = at + 1; i < tokens.Count && tokens[i].Line == tokens[at].Line && tokens[i].Kind != TokenKind.Newline; i++)
            last = tokens[i];
        return (last.EndLine, last.EndColumn);
    }

    private static int IndexAt(IReadOnlyList<Token> tokens, SourceLocation location)
    {
        for (var i = 0; i < tokens.Count; i++)
            if (tokens[i].Line == location.Line && tokens[i].Column == location.Column)
                return i;
        return -1;
    }
}
