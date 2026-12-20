using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp;

/// <summary>
/// The client's latest text of a document, analyzed with a blank (<c>___</c>) in place of the word at the cursor and
/// with the brackets the author has not closed yet. Help at the cursor reads the scope, the expected type and the
/// enclosing call from the blank, so it follows the text being typed and not the last version that parsed.
/// </summary>
/// <param name="Snapshot">The analysis of the drafted text.</param>
/// <param name="Start">Where the word at the cursor starts, the same in the client's text and in the draft.</param>
/// <param name="Hole">Where the blank starts, which is <paramref name="Start"/>; null when no draft with a blank
/// parses and <paramref name="Snapshot"/> holds the text as written.</param>
internal sealed record EditorDraft(DocumentSnapshot Snapshot, SourceLocation Start, SourceLocation? Hole)
{
    public const string Blank = "___";

    /// <summary>The draft at the cursor, or null when the server holds no analysis for the document or no draft
    /// parses. Throws <see cref="OperationCanceledException"/> when <paramref name="token"/> is cancelled or the
    /// client's text changes while the draft is analyzed, so no answer describes a text the client no longer
    /// holds.</summary>
    /// <param name="writtenFirst">Try the text as written before a blank, for a request that reads what is around
    /// the cursor and not a value at it.</param>
    public static EditorDraft? At(
        TrulicWorkspace workspace, string uri, int line, int column, CancellationToken token, bool writtenFirst = false)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var latest = workspace.Latest(uri);
        var text = latest?.Content ?? workspace.Snapshot(uri)?.Content;
        if (text is null)
            return null;
        var map = new LineMap(text);
        if (line < 1 || line > map.LineCount)
            return null;
        var cursor = Math.Min(map.LineStart(line) + Math.Max(column, 1) - 1, map.LineEnd(line));
        var start = cursor;
        while (start > 0 && TrulicIdentifier.IsContinue(text[start - 1]))
            start--;
        var end = cursor;
        while (end < text.Length && TrulicIdentifier.IsContinue(text[end]))
            end++;
        var lineEnd = text.IndexOfAny(['\r', '\n'], end) is var found and >= 0 ? found : text.Length;
        var closers = Closers(Lexer.Tokenize(text[..start]).Tokens);
        var path = TrulicWorkspace.LocalPathOrNull(uri);

        var candidates = Candidates(closers);
        if (writtenFirst)
            candidates = candidates.OrderBy(candidate => candidate.Insert.Length > 0);
        foreach (var (insert, restOfLine) in candidates)
        {
            var drafted = insert.Length == 0 ? text : text[..start] + insert + text[(restOfLine ? lineEnd : end)..];
            if (Parse(drafted, path) is not { } parsed)
                continue;
            var location = map.GetLocation(start);
            token.ThrowIfCancellationRequested();
            var snapshot = workspace.AnalyzeDraft(uri, parsed.Source, parsed.Tokens, latest?.Version, token);
            if (latest is not null && workspace.Latest(uri) != latest)
                throw new OperationCanceledException("The document changed while the request ran.");
            return snapshot is null ? null : new EditorDraft(snapshot, location, insert.Length == 0 ? null : location);
        }
        return null;
    }

    /// <summary>The texts to put in place of the word at the cursor, the most precise first: the blank alone, the
    /// blank with the brackets that are still open, the same in place of the rest of the line, that with a blank
    /// expectation, and last the text as written.</summary>
    private static IEnumerable<(string Insert, bool RestOfLine)> Candidates(string closers)
    {
        yield return (Blank, false);
        if (closers.Length > 0)
        {
            yield return (Blank + closers, false);
            yield return (Blank + closers, true);
            // A verify row that states no expectation yet.
            yield return (Blank + closers + " == " + Blank, true);
        }
        yield return ("", false);
    }

    /// <summary>The closing brackets of each <c>(</c> and <c>[</c> still open after the last open <c>{</c>, innermost
    /// first. A brace stays open: the text after the cursor closes the block it opens.</summary>
    private static string Closers(IReadOnlyList<Token> tokens)
    {
        var open = new Stack<TokenKind>();
        foreach (var token in tokens)
        {
            switch (token.Kind)
            {
                case TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace:
                    open.Push(token.Kind);
                    break;
                case TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace when open.Count > 0:
                    open.Pop();
                    break;
            }
        }
        var closers = new System.Text.StringBuilder();
        foreach (var kind in open)
        {
            if (kind == TokenKind.LBrace)
                break;
            closers.Append(kind == TokenKind.LParen ? ')' : ']');
        }
        return closers.ToString();
    }

    private static (SourceModule Source, IReadOnlyList<Token> Tokens)? Parse(string text, string? path)
    {
        var (source, _, lex) = SourceModule.TryParseWithLex(text, path);
        return source is null ? null : (source, lex.Tokens);
    }
}
