using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>compile fix</c> rename for a foreign spelling that has one
/// (ADR-0038, #1246): <c>DateTime</c> → <c>LocalDateTime</c>, in a type
/// position and as a literal constructor head (<c>DateTime("…")</c>). The
/// width spellings get no fix, because the bound a <c>check</c> clause
/// states is the author's (<see cref="ForeignTypeSpellings.FixedSpelling"/>).
/// <para>
/// A surgical text edit over the original source, so formatting and comments
/// stay. It reads tokens, not the tree, because a type reference carries no
/// span of its own: a name token is renamed unless it is a member
/// (<c>x.DateTime</c>), a field or label (<c>DateTime: …</c>) or the name a
/// declaration introduces (<c>type DateTime …</c>). A system that declares
/// the name anywhere owns it, so the caller passes
/// the names it declares and nothing is renamed then.
/// </para>
/// </summary>
public static class ForeignSpellingRewriter
{
    /// <summary>The outcome of one file: the rewritten text, or the input
    /// when nothing matched; null only on a lex failure.</summary>
    public sealed record RewriteResult(string? Output, int Applied, IReadOnlyList<Diagnostic> Diagnostics);

    private static readonly HashSet<TokenKind> DeclarationKeywords =
    [
        TokenKind.Type, TokenKind.Shape, TokenKind.Entity, TokenKind.Union, TokenKind.Enum,
        TokenKind.Trait, TokenKind.Error, TokenKind.Pure, TokenKind.Contextual, TokenKind.Extern,
        TokenKind.Tag, TokenKind.Projection,
    ];

    /// <summary>The foreign spellings with a fix that <paramref name="source"/>
    /// declares as names of its own, so a system-wide caller can decline.</summary>
    public static ISet<string> DeclaredFixableNames(string source)
    {
        var lex = Lexer.Tokenize(source);
        var tokens = Significant(lex.Tokens);
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < tokens.Count; i++)
        {
            if (IsName(tokens[i]) && ForeignTypeSpellings.FixedSpelling(tokens[i].Value) is not null
                && DeclarationKeywords.Contains(tokens[i - 1].Kind))
                names.Add(tokens[i].Value);
        }
        return names;
    }

    public static RewriteResult Rewrite(string source, ISet<string>? declaredBySystem = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new RewriteResult(null, 0, lex.Diagnostics);

        var tokens = Significant(lex.Tokens);
        var edits = new List<(int Line, int Column, int Length, string Text)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!IsName(token) || ForeignTypeSpellings.FixedSpelling(token.Value) is not { } fixedName)
                continue;
            if (declaredBySystem?.Contains(token.Value) == true)
                continue;
            var previous = i > 0 ? tokens[i - 1].Kind : TokenKind.Newline;
            var next = i + 1 < tokens.Count ? tokens[i + 1].Kind : TokenKind.Eof;
            if (previous == TokenKind.Dot || next == TokenKind.Colon || DeclarationKeywords.Contains(previous))
                continue;
            edits.Add((token.Line, token.Column, token.Value.Length, fixedName));
        }
        if (edits.Count == 0)
            return new RewriteResult(source, 0, []);
        return new RewriteResult(Apply(source, edits), edits.Count, []);
    }

    private static bool IsName(Token token) =>
        token.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier;

    private static List<Token> Significant(IReadOnlyList<Token> tokens) =>
        tokens.Where(t => t.Kind is not (TokenKind.Newline or TokenKind.DocComment or TokenKind.RationaleText))
            .ToList();

    private static string Apply(string source, List<(int Line, int Column, int Length, string Text)> edits)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                lineStarts.Add(i + 1);
        var builder = new StringBuilder(source);
        foreach (var (line, column, length, text) in edits
                     .OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
        {
            var start = lineStarts[line - 1] + column - 1;
            builder.Remove(start, length).Insert(start, text);
        }
        return builder.ToString();
    }
}
