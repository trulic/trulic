using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Fixes;

internal static partial class DiagnosticFixes
{
    /// <summary>The fix that replaces the lines of <paramref name="tree"/> that the formatter writes differently.</summary>
    public static SourceFix Format(SyntaxTree tree, string formatted)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(formatted);
        var text = tree.Text;
        var shorter = Math.Min(text.Length, formatted.Length);
        var start = 0;
        while (start < shorter && text[start] == formatted[start]) start++;
        while (start > 0 && text[start - 1] != '\n') start--;
        var same = 0;
        while (same < shorter - start && text[^(same + 1)] == formatted[^(same + 1)]) same++;
        while (same > 0 && !(StartsLine(text, text.Length - same) && StartsLine(formatted, formatted.Length - same))) same--;
        return new SourceFix("Format the file",
            [new SourceChange(tree.GetLocation(start), tree.GetLocation(text.Length - same), formatted[start..^same])]);

        static bool StartsLine(string text, int offset) => offset == 0 || text[offset - 1] == '\n';
    }

    private static List<TextChange> Changes(SourceFix fix, SyntaxTree tree) =>
        fix.Changes.Select(change =>
        {
            var start = tree.GetOffset(change.Start);
            return new TextChange(new SourceSpan(start, tree.GetOffset(change.End) - start), change.Replacement);
        }).ToList();

    private static IEnumerable<TextChange> RejectionEdits(SourceFix fix, SyntaxTree tree)
    {
        var changes = Changes(fix, tree);
        foreach (var change in fix.RemoveTrailingComma ? changes : KeepRejectsWithItsFirstKind(changes, tree))
        {
            if (!fix.RemoveTrailingComma)
            {
                foreach (var edit in PreserveClauseComments(change, tree))
                    yield return edit;
                continue;
            }

            yield return change;
            if (TokenFrom(tree, change.Span.End) is { Kind: TokenKind.Comma } comma)
                yield return SyntaxEdits.Replace(comma, "");
        }
    }

    /// <summary>The first token, other than a line break, that starts at or after <paramref name="offset"/>.</summary>
    private static SyntaxToken? TokenFrom(SyntaxTree tree, int offset)
    {
        SyntaxToken? token = tree.FindToken(offset);
        if (token.Span.Start < offset) token = token.NextToken();
        while (token is { Kind: TokenKind.Newline }) token = token.NextToken();
        return token;
    }

    /// <summary>The comments that start in <c>[start, end)</c>, in source order.</summary>
    private static List<SyntaxTrivia> CommentsIn(SyntaxTree tree, int start, int end)
    {
        var comments = new List<SyntaxTrivia>();
        for (SyntaxToken? token = tree.FindToken(start); token is not null && token.Position < end; token = token.NextToken())
            comments.AddRange(token.LeadingTrivia.Concat(token.TrailingTrivia)
                .Where(trivia => trivia.IsComment && trivia.Position >= start && trivia.Position < end));
        return comments;
    }

    private static IReadOnlyList<TextChange> KeepRejectsWithItsFirstKind(IReadOnlyList<TextChange> changes, SyntaxTree tree)
    {
        if (changes is not [var leading, ..] || leading.NewText.Length != 0
            || tree.GetLocation(leading.Span.Start).Line == tree.GetLocation(leading.Span.End).Line)
            return changes;
        SyntaxToken? keyword = tree.FindToken(leading.Span.Start);
        if (keyword.Span.Start >= leading.Span.Start) keyword = keyword.PreviousToken();
        while (keyword is { Kind: TokenKind.Newline }) keyword = keyword.PreviousToken();
        if (keyword is not { Kind: TokenKind.Rejects } || CommentsIn(tree, leading.Span.Start, leading.Span.End).Count == 0)
            return changes;

        // A line break after `rejects` cannot precede its first kind.
        var updated = changes.ToList();
        var end = leading.Span.End;
        updated[0] = new TextChange(new SourceSpan(keyword.Span.Start, end - keyword.Span.Start),
            SyntaxEdits.StartsLine(keyword) ? "" : tree.Lines.LineBreak + new string(' ', tree.GetLocation(end).Column - 1));
        if (updated.Count > 1 && updated[1].Span.Start == end)
            updated[1] = updated[1] with { NewText = "rejects " + updated[1].NewText };
        else
            updated.Insert(1, TextChange.Insert(end, "rejects "));
        return updated;
    }

    private static IEnumerable<TextChange> PreserveClauseComments(TextChange change, SyntaxTree tree)
    {
        var start = change.Span.Start;
        var end = change.Span.End;
        var comments = CommentsIn(tree, start, end).Select(comment => comment.Position).ToList();
        if (comments.Count == 0)
        {
            yield return change;
            yield break;
        }

        var tokens = new List<SyntaxToken>();
        for (SyntaxToken? token = tree.FindToken(start); token is not null && token.Span.Start < end; token = token.NextToken())
            if (token.Kind != TokenKind.Newline && token.Span.Start >= start && token.Span.End <= end)
                tokens.Add(token);
        var runs = tokens.GroupBy(token => comments.Count(comment => comment < token.Span.Start));
        var replacement = change.NewText;
        int Line(int offset) => tree.GetLocation(offset).Line;
        foreach (var run in runs)
        {
            var first = run.First();
            var cut = run.Last().Span.End;
            var beforeComment = run.Key < comments.Count && Line(comments[run.Key]) == Line(cut);
            if (beforeComment)
                cut = comments[run.Key];
            else if (run.Key == comments.Count && Line(end) == Line(cut))
                cut = end;
            yield return new TextChange(new SourceSpan(first.Span.Start, cut - first.Span.Start),
                beforeComment && replacement.Length > 0 && !char.IsWhiteSpace(replacement[^1]) ? replacement + " " : replacement);
            replacement = "";
        }
    }

    /// <summary>The edit that adds <paramref name="row"/> to <paramref name="name"/>, planned on
    /// <paramref name="tree"/>, the parsed text of the document that <paramref name="module"/> comes
    /// from. <see cref="RowSuggestion"/> still reads the Ast (phase 3 of #1651).</summary>
    internal static TextChange? SuggestedRowEdit(SyntaxTree tree, ParsedModule module, string name, string row,
        FormattingOptions? formatting)
    {
        if (RowSuggestion.PlanOne(tree, module, name, [row], formatting)
            is not var (planned, insertion, formatted))
            return null;
        if (!formatted)
            // Plan writes the source's own line break.
            return insertion;

        static DeclarationSyntax Owner(SyntaxTree t, string n) => ModuleSyntax.Of(t)!.Declarations.Single(declaration => declaration switch {
            FunctionDeclarationSyntax function => function.Name == n,
            TypeAliasDeclarationSyntax alias => "check:" + alias.Name == n,
            _ => false,
        });
        static IReadOnlyList<VerifyBlockSyntax> Blocks(DeclarationSyntax owner) => owner switch {
            FunctionDeclarationSyntax function => function.VerifyBlocks,
            TypeAliasDeclarationSyntax alias => alias.VerifyBlocks,
            _ => [],
        };
        // A block's text runs from its `verify` keyword; a doc comment above it stays.
        static SourceSpan? BlockSpan(VerifyBlockSyntax block) =>
            block.Node.ChildToken(TokenKind.Verify) is { } verify
                ? new SourceSpan(verify.Span.Start, block.Node.Span.End - verify.Span.Start)
                : null;
        var originalOwner = Owner(tree, name);
        var originalBlock = Blocks(originalOwner) is { Count: > 0 } blocks ? blocks[0] : null;
        var updated = RowSuggestion.Apply(planned, insertion);
        var (parsed, _, updatedTree) = TrulicParser.TryParseWithTree(updated);
        // The block's text as the plan wrote it: its line breaks, also those in a comment, stay as they are.
        if (parsed is null || BlockSpan(Blocks(Owner(updatedTree, name))[0]) is not { } written)
            return null;
        var blockText = updated.Substring(written.Start, written.Length);
        var newline = tree.Lines.LineBreak;
        // A function without a block takes the formatted body, which ends with the new block.
        if (originalBlock is null && originalOwner is FunctionDeclarationSyntax { Body: { } body }
            && Owner(updatedTree, name) is FunctionDeclarationSyntax { Body: { } updatedBody })
            return new TextChange(body.Node.Span,
                updated.Substring(updatedBody.Node.Span.Start, updatedBody.Node.Span.Length).ReplaceLineEndings(newline));
        SourceSpan? replaced = originalBlock is not null
            ? BlockSpan(originalBlock)
            : originalOwner is TypeAliasDeclarationSyntax alias && alias.Checks is [.., var check] ? new SourceSpan(check.Node.Span.End, 0) : null;
        if (replaced is not { } span)
            return null;
        // A new block holds only the rows: its text, from a formatted copy of the file, takes the file's line break.
        return new TextChange(span, originalBlock is not null
            ? blockText
            : (originalOwner is TypeAliasDeclarationSyntax ? newline : "") + blockText.ReplaceLineEndings(newline) + newline);
    }
}
