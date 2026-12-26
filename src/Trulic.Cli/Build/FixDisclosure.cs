using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Fixes;

namespace Trulic.Cli.Build;

/// <summary>Whether a fix writes a value that the generated documentation hides. A fix writes a value again when the text
/// it replaces holds the value, as the canonical format and a moved block do. The analysis found any other value.</summary>
internal sealed class FixDisclosure
{
    private readonly DocDiagnosticRedaction _redaction;
    private readonly HashSet<string> _withheld;
    private readonly HashSet<(TokenKind Kind, string Value)> _hidden;

    public FixDisclosure(IReadOnlyList<BoundModule> modules, DocDiagnosticRedaction redaction)
    {
        _redaction = redaction;
        _withheld = DocListing.Withheld(modules, new DocRedaction(modules));
        var hidden = new DocHiddenSource(modules);
        _hidden = [.. modules.SelectMany(module => hidden.Of(module.Syntax)).SelectMany(value => Values(value.ToString()))];
    }

    /// <param name="shown">The text of the diagnostic as the report shows it.</param>
    public bool WritesProtectedValue(FixScope scope, DiagnosticFix fix, string shown)
    {
        var replaced = fix.Edits.SelectMany(edit => Values(scope.Modules[edit.Module].Source.Tree.Text
            .Substring(edit.Change.Span.Start, edit.Change.Span.Length))).ToHashSet();
        var isProtected = fix.Edits.Any(edit => scope.Modules[edit.Module].Source.Tree is var tree && _redaction.ProtectsPartOf(
            NameOf(edit), tree.GetLocation(edit.Change.Span.Start), tree.GetLocation(edit.Change.Span.End)));
        var named = Values(shown).Where(value => value.Kind == TokenKind.TypeIdentifier).ToHashSet();
        return fix.Edits.Any(edit => Values(edit.Change.NewText).Any(value => replaced.Contains(value)
            ? value.Kind switch
            {
                TokenKind.TypeIdentifier => IsHidden(edit, value),
                TokenKind.True or TokenKind.False => isProtected && _hidden.Contains(value),
                _ => isProtected || IsHidden(edit, value),
            }
            : isProtected && !named.Contains(value)));

        string NameOf(FixEdit edit) => scope.Modules[edit.Module].Source.Name;

        // The source can repeat a hidden value at a place that no page hides.
        bool IsHidden(FixEdit edit, (TokenKind, string) value) => _withheld.Contains(NameOf(edit)) && _hidden.Contains(value);
    }

    /// <summary>The literals in <paramref name="text"/> and in its comments, and the names of cases and constants.</summary>
    private static IEnumerable<(TokenKind Kind, string Value)> Values(string text)
    {
        var read = Lexer.Tokenize(text);
        return read.Tokens
            .Where((token, i) => token.Kind switch
            {
                TokenKind.StringLiteral or TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral
                    or TokenKind.True or TokenKind.False => true,
                // `Rank` in `Rank.Captain` states no value.
                TokenKind.TypeIdentifier => i + 1 == read.Tokens.Count || read.Tokens[i + 1].Kind != TokenKind.Dot,
                _ => false,
            })
            .Select(token => (token.Kind, token.Value))
            .Concat(read.Trivia.SelectMany(comment => Values(comment.Value)));
    }
}
