using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Fixes;

internal static class VerifyRowInsertion
{
    /// <summary>The insertion that adds <paramref name="row"/> to the last verify block of
    /// <paramref name="function"/>, or a new block named <paramref name="block"/> with it last in the body.</summary>
    public static TextChange? For(SyntaxTree tree, FunctionDeclarationSyntax function, string row, string block = "boundary") =>
        For(tree, function, [row], block);

    /// <summary>The insertion that adds <paramref name="rows"/>, in order, as <see cref="For(SyntaxTree, FunctionDeclarationSyntax, string, string)"/> adds one.</summary>
    public static TextChange? For(SyntaxTree tree, FunctionDeclarationSyntax function, IReadOnlyList<string> rows, string block)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(rows);
        var newline = tree.Lines.LineBreak;
        var functionIndent = IndentationAt(tree, function.Location);

        if (function.VerifyBlocks.Count > 0)
        {
            var last = function.VerifyBlocks[^1];
            var node = last.Node;
            if (node.LastToken() is not { Kind: TokenKind.RBrace } close)
                return null;
            var blockIndent = SyntaxEdits.Indentation(node.ChildToken(TokenKind.Verify)!);
            var rowIndent = last.Assertions.Count > 0 && last.Assertions[^1].Location.Line != last.Location.Line
                ? IndentationAt(tree, last.Assertions[^1].Location)
                : blockIndent + Unit(blockIndent, functionIndent);
            var row = string.Join(newline + rowIndent, rows);
            if (SyntaxEdits.StartsLine(close))
                return TextChange.Insert(SyntaxEdits.LineStart(close), $"{rowIndent}{row}{newline}");
            // A block on one line opens onto its own lines.
            if (node.ChildToken(TokenKind.LBrace) is { } open && open.Location.Line == close.Location.Line)
            {
                var written = tree.Text.Substring(open.Span.End, close.Span.Start - open.Span.End).Trim();
                return new TextChange(new SourceSpan(open.Span.End, close.Span.Start - open.Span.End),
                    newline + (written.Length == 0 ? "" : rowIndent + written + newline) + rowIndent + row + newline + blockIndent);
            }
            // `}` shares its line with the block's rows: break before it.
            return Before(close, $"{newline}{rowIndent}{row}{newline}{blockIndent}");
        }

        var unit = function.Body?.Statements is [var first, ..] && SyntaxEdits.StartsLine(first.Node.FirstToken()!)
            ? Unit(IndentationAt(tree, first.Location), functionIndent)
            : "  ";
        return VerificationLayout.AppendBlock(function, [$"verify \"{block}\" {{", .. rows.Select(row => unit + row), "}"], unit);
    }

    /// <summary>Replaces the spaces and tabs right before <paramref name="brace"/> with <paramref name="text"/>.</summary>
    private static TextChange Before(SyntaxToken brace, string text)
    {
        var before = brace.LeadingTrivia.Count > 0 ? brace.LeadingTrivia : brace.PreviousToken()?.TrailingTrivia ?? [];
        var start = before.Count > 0 && before[^1].Kind == SyntaxTriviaKind.Whitespace ? before[^1].Position : brace.Span.Start;
        return new TextChange(new SourceSpan(start, brace.Span.Start - start), text);
    }

    private static string IndentationAt(SyntaxTree tree, SourceLocation location) =>
        tree.FindToken(location) is { } token ? SyntaxEdits.Indentation(token) : "";

    private static string Unit(string inner, string outer) =>
        inner.Length > outer.Length && inner.StartsWith(outer, StringComparison.Ordinal)
            ? inner[outer.Length..]
            : "  ";
}
