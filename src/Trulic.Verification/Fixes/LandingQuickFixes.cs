using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Fixes;

internal static class LandingQuickFixes
{
    internal sealed record Fix(string Title, IReadOnlyList<TextChange> Edits);

    internal sealed record Reading(
        string Expression, string Alias, string? Rejection, IReadOnlyDictionary<string, string> Inputs);

    private static readonly Regex Counterexample = new(
        @"^`(?<expr>.+?)` may not be a valid (?<alias>[A-Za-z_][A-Za-z0-9_]*): Z3 found "
        + @"(?:(?:it can be (?<value>.+?)|that for (?<inputs>.+?) it is (?<result>.+?)), which fails"
        // A record's counterexample names the check it fails, not the record.
        + @"|that for (?<inputs>.+?) it fails) `.*?`"
        + @"(?: \((?<rejection>[A-Za-z_][A-Za-z0-9_.]*)\))?\.$",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex Unprovable = new(
        @"^cannot prove that `(?<expr>.+?)` is a valid (?<alias>[A-Za-z_][A-Za-z0-9_]*): ",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex Arrow = new(
        @"^(?:cannot prove that )?`[A-Za-z_][A-Za-z0-9_]*`'s `",
        RegexOptions.CultureInvariant);

    private static readonly Regex Input = new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_]*) = (?<value>[^,]+)",
        RegexOptions.CultureInvariant);

    public static Reading? Read(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var newline = message.IndexOf('\n', StringComparison.Ordinal);
        if (newline >= 0)
            message = message[..newline].TrimEnd('\r');
        if (Arrow.IsMatch(message))
            return null;
        if (Counterexample.Match(message) is { Success: true } found)
        {
            var expression = found.Groups["expr"].Value;
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (found.Groups["value"].Success)
            {
                if (IsName(expression))
                    inputs[expression] = found.Groups["value"].Value;
            }
            else
            {
                foreach (Match input in Input.Matches(found.Groups["inputs"].Value))
                    inputs[input.Groups["name"].Value] = input.Groups["value"].Value.Trim();
            }
            return new Reading(
                expression,
                found.Groups["alias"].Value,
                found.Groups["rejection"].Success ? found.Groups["rejection"].Value : null,
                inputs);
        }
        if (Unprovable.Match(message) is { Success: true } unread)
        {
            return new Reading(
                unread.Groups["expr"].Value, unread.Groups["alias"].Value, null,
                new Dictionary<string, string>(StringComparer.Ordinal));
        }
        return null;
    }

    public static Fix? DeclareRejection(SyntaxTree tree, FunctionDeclarationSyntax function, Reading reading)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Rejection is not { } rejection || function.Params.Count == 0)
            return null;
        var arguments = new List<string>(function.Params.Count);
        foreach (var parameter in function.Params)
        {
            if (parameter.Name is not { } name || !reading.Inputs.TryGetValue(name, out var value))
                return null;
            arguments.Add(value);
        }
        if (Clause(tree, function, rejection) is not { } clause)
            return null;
        var row = $"({string.Join(", ", arguments)}) rejects {rejection}";
        if (VerifyRowInsertion.For(tree, function, row) is not { } witness)
            return null;
        return new Fix(
            $"Declare `rejects {rejection}` on {function.Name} and add the row `{row}`",
            [clause, witness]);
    }

    public static Fix? WrapInMatch(
        SyntaxTree tree, SourceModule module, int line, int column, Reading reading, BoundModule? hir = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Rejection is not { } rejection
            || ModuleSyntax.Of(tree)?.Declarations.OfType<TypeAliasDeclarationSyntax>().FirstOrDefault(a => a.Name == reading.Alias) is not { } alias)
            return null;
        var bound = hir ?? HirBinder.Bind([module.Module])[0];
        if (bound.DeclarationsOf<BoundTypeAliasDecl>().FirstOrDefault(a => a.Name == reading.Alias && a.Location == alias.Location) is not { } declared
            || SureLandingAnalyzer.AcceptedConstant(declared, bound.Analysis) is not { } fallback)
            return null;
        // The expression the message names, as written at the diagnostic.
        if (tree.FindToken(new SourceLocation(line, column)) is not { } first)
            return null;
        var start = first.Span.Start;
        SyntaxNode? expression = null;
        for (var node = first.Parent; node is not null && node.Span.Start == start && expression is null; node = node.Parent)
            if (node.ToString() == reading.Expression)
                expression = node;
        if (expression is null)
            return null;
        var indent = SyntaxEdits.Indentation(expression);
        var newline = tree.Lines.LineBreak;
        var wrapped = $"match {alias.Name}({reading.Expression}) {{{newline}"
            + $"{indent}  {rejection} => {fallback}{newline}"
            + $"{indent}  landed => landed{newline}"
            + $"{indent}}}";
        return new Fix(
            $"Handle `{rejection}`: wrap `{reading.Expression}` in `match {alias.Name}(…)`",
            [SyntaxEdits.Replace(expression, wrapped)]);
    }

    /// <summary>The kind added to the function's <c>rejects</c> clause when that clause starts its line, or a
    /// new clause line before the function's first clause after its header, or before its body. A body that opens
    /// on the signature line moves to a line of its own, below the clause.</summary>
    private static TextChange? Clause(SyntaxTree tree, FunctionDeclarationSyntax function, string rejection)
    {
        if (function.Node.ChildNode(SyntaxKind.RejectsClause) is { } clause)
        {
            return SyntaxEdits.StartsLine(clause)
                ? TextChange.Insert(clause.Span.End, $" | {rejection}")
                : null;
        }
        var header = function.Location.Line;
        var newline = tree.Lines.LineBreak;
        var functionIndent = IndentationAt(tree, function.Location);
        var clauseIndent = function.Checks.Count > 0 && function.Checks[0].Location.Line > header
            ? IndentationAt(tree, function.Checks[0].Location)
            : functionIndent + "  ";
        SyntaxElement? next = function.Checks.Select(c => c.Location)
            .Concat(function.VerificationBeforeBody.Select(b => b.Location))
            .Where(l => l.Line > header)
            .OrderBy(l => l.Line)
            .Select(tree.FindToken)
            .FirstOrDefault();
        if (next is null)
        {
            if (function.Body?.Node.FirstToken() is not { Kind: TokenKind.LBrace } open
                || function.VerificationBeforeBody.Count > 0 || function.Checks.Count > 0)
                return null;
            if (!SyntaxEdits.StartsLine(open))
            {
                // `): Integer {` becomes `): Integer`, the clause, and `{` on its own line. A comment stays on the first line.
                if (open.PreviousToken() is not { } before || before.Location.Line != open.Location.Line)
                    return null;
                var start = open.Span.Start;
                while (tree.Text[start - 1] is ' ' or '\t') start--;
                return new TextChange(new SourceSpan(start, open.Span.Start - start),
                    $"{newline}{clauseIndent}rejects {rejection}{newline}{functionIndent}");
            }
            next = open;
        }
        return TextChange.Insert(SyntaxEdits.LineStart(next), $"{clauseIndent}rejects {rejection}{newline}");
    }

    private static string IndentationAt(SyntaxTree tree, SourceLocation location) =>
        tree.FindToken(location) is { } token ? SyntaxEdits.Indentation(token) : "";

    private static bool IsName(string text) =>
        text.Length > 0 && (char.IsLetter(text[0]) || text[0] == '_') && text.All(c => char.IsLetterOrDigit(c) || c == '_');
}
