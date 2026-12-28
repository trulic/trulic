using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Refactoring;

internal static class DecisionEdits
{
    public const string NameRule = "use a nonreserved name that starts with an uppercase letter or a positive number without leading zeros";

    public static bool IsNumber(string name) =>
        name.Length > 0 && name[0] != '0' && name.All(char.IsAsciiDigit);

    public static bool ValidName(string name) =>
        IsNumber(name) || TrulicIdentifier.IsValid(name) &&
            Lexer.Tokenize(name) is { Diagnostics.Count: 0, Tokens: [{ Kind: TokenKind.TypeIdentifier }, ..] };

    public static SyntaxToken? InlineAt(DocumentSnapshot snapshot, int line, int column)
    {
        if (snapshot.Decisions == DecisionIndex.Empty || snapshot.IsReadOnly)
            return null;
        var offset = RefactorPositions.Offset(snapshot.Tree, line, column);
        if (offset < 0 || snapshot.Tree.FindToken(offset).Parent is not { Kind: SyntaxKind.DecisionMarker } marker ||
            offset < marker.Span.Start || offset >= marker.Span.End ||
            snapshot.Decisions.Resolve(marker) is not { Definition: null, Restricted: false })
            return null;
        return marker.ChildToken(TokenKind.StringLiteral);
    }

    private static IEnumerable<string> LocalNames(DocumentSnapshot snapshot) =>
        snapshot.Tree.Root.DescendantNodes().Where(n => n.Kind == SyntaxKind.DecisionMarker)
            .Select(SyntaxView.Of).OfType<DecisionMarkerSyntax>()
            .Where(m => m.Qualifier is null).Select(m => m.Name).OfType<string>();

    public static string NextNumber(DocumentSnapshot snapshot)
    {
        var highest = LocalNames(snapshot).Where(IsNumber)
            .Select(n => BigInteger.Parse(n, CultureInfo.InvariantCulture)).DefaultIfEmpty().Max();
        return (highest + 1).ToString(CultureInfo.InvariantCulture);
    }

    public static ExtractOutcome Extract(TrulicWorkspace workspace, string uri, int line, int column, int? version, string input)
    {
        if (workspace.Snapshot(uri) is not { } snapshot || version != snapshot.Version ||
            InlineAt(snapshot, line, column) is not { } literal)
            return ExtractOutcome.NotApplicable();
        var name = TrulicIdentifier.Canonicalize(input);
        if (!ValidName(name))
            return ExtractOutcome.Refused(new RenameRefusal(DiagnosticCodes.RenameInvalidName,
                $"Cannot extract this decision. Please {NameRule}.", uri, line, column));
        if (snapshot.Decisions.NameInUse(snapshot.Hir!.Name, name))
            return ExtractOutcome.Refused(new RenameRefusal(DiagnosticCodes.RenameConflict,
                "The module already uses that decision name.", uri, line, column));

        var lines = snapshot.Tree.Lines;
        var newline = lines.LineBreak;
        var prefix = snapshot.Content.EndsWith(newline, StringComparison.Ordinal) ? newline : newline + newline;
        var record = $"{prefix}[#{name}]: {literal.Text}{newline}";
        RangeEdit[] edits =
        [
            RangeEdit.From(uri, lines, new TextChange(literal.Span, name), version),
            RangeEdit.From(uri, lines, new TextChange(new SourceSpan(snapshot.Content.Length, 0), record), version),
        ];
        return RefactorCheck.Refusal(workspace, edits, "extract this decision", uri, line, column) is { } refusal
            ? ExtractOutcome.Refused(refusal) : new ExtractOutcome(edits, null);
    }
}
