using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

internal static class VerifyRowInsertion
{
    /// <summary>The insertion that adds <paramref name="row"/> to the last verify block of
    /// <paramref name="function"/>, or a new <c>boundary</c> block with it before the body.</summary>
    public static TextChange? For(SyntaxTree tree, FunctionDecl function, string row)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(row);
        var newline = tree.Lines.LineBreak;
        var functionIndent = IndentationAt(tree, function.Location);

        if (function.VerifyBlocks.Count > 0)
        {
            var block = function.VerifyBlocks[^1];
            if (tree.FindNode(block.Location, kind: SyntaxKind.VerifyBlock) is not { } node
                || node.LastToken() is not { Kind: TokenKind.RBrace } close)
                return null;
            var blockIndent = SyntaxEdits.Indentation(node.ChildToken(TokenKind.Verify)!);
            var rowIndent = block.Assertions.Count > 0 && block.Assertions[^1].Location.Line != block.Location.Line
                ? IndentationAt(tree, block.Assertions[^1].Location)
                : blockIndent + Unit(blockIndent, functionIndent);
            if (SyntaxEdits.StartsLine(close))
                return TextChange.Insert(SyntaxEdits.LineStart(close), $"{rowIndent}{row}{newline}");
            // `}` shares its line with the block's rows: break before it.
            return Before(close, $"{newline}{rowIndent}{row}{newline}{blockIndent}");
        }

        if (function.Body is null
            || tree.FindNode(function.Body.Location, kind: SyntaxKind.Block)?.FirstToken() is not { Kind: TokenKind.LBrace } open)
            return null;
        var clauseIndent = function.Checks.Count > 0
            ? IndentationAt(tree, function.Checks[0].Location)
            : functionIndent + "  ";
        var unit = Unit(clauseIndent, functionIndent);
        var verify = $"{clauseIndent}verify \"boundary\" {{{newline}{clauseIndent}{unit}{row}{newline}{clauseIndent}}}{newline}";
        if (SyntaxEdits.StartsLine(open))
            return TextChange.Insert(SyntaxEdits.LineStart(open), verify);
        // `{` ends the header line: the block goes between them.
        return Before(open, newline + verify + functionIndent);
    }

    /// <summary>Replaces the spaces and tabs right before <paramref name="brace"/> with <paramref name="text"/>.</summary>
    private static TextChange Before(SyntaxToken brace, string text)
    {
        var before = brace.LeadingTrivia.Count > 0 ? brace.LeadingTrivia : brace.PreviousToken()?.TrailingTrivia ?? [];
        var start = before.Count > 0 && before[^1].Kind == SyntaxTriviaKind.Whitespace ? before[^1].Position : brace.Span.Start;
        return new TextChange(new SourceSpan(start, brace.Span.Start - start), text);
    }

    private static string IndentationAt(SyntaxTree tree, SourceLocation location)
    {
        var offset = tree.GetOffset(location);
        return offset < 0 ? "" : SyntaxEdits.Indentation(tree.FindToken(offset));
    }

    private static string Unit(string inner, string outer) =>
        inner.Length > outer.Length && inner.StartsWith(outer, StringComparison.Ordinal)
            ? inner[outer.Length..]
            : "  ";
}
