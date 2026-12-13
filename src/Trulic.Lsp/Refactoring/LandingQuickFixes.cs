using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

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

    public static Fix? DeclareRejection(SyntaxTree tree, FunctionDecl function, Reading reading)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Rejection is not { } rejection || function.Params.Count == 0)
            return null;
        var arguments = new List<string>(function.Params.Count);
        foreach (var parameter in function.Params)
        {
            if (!reading.Inputs.TryGetValue(parameter.Name, out var value))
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
        SyntaxTree tree, ModuleDecl module, int line, int column, Reading reading)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Rejection is not { } rejection
            || module.Declarations.OfType<TypeAliasDecl>().FirstOrDefault(a => a.Name == reading.Alias) is not { } alias
            || SureLandingAnalyzer.AcceptedConstant(alias, ModuleAnalysis.Build(module)) is not { } fallback)
            return null;
        // The expression the message names, as written at the diagnostic.
        var start = tree.GetOffset(new SourceLocation(line, column));
        if (start < 0 || tree.FindToken(start) is not { } first || first.Span.Start != start)
            return null;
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
    /// new clause line before the function's first clause after its header, or before a body that starts
    /// its line.</summary>
    private static TextChange? Clause(SyntaxTree tree, FunctionDecl function, string rejection)
    {
        if (function.RejectsClauseLocation is { } existing)
        {
            return tree.FindNode(existing, kind: SyntaxKind.RejectsClause) is { } clause && SyntaxEdits.StartsLine(clause)
                ? TextChange.Insert(clause.Span.End, $" | {rejection}")
                : null;
        }
        var header = function.Location.Line;
        SyntaxElement? next = function.Checks.Select(c => c.Location)
            .Concat(function.VerifyBlocks.Select(b => b.Location))
            .Concat(function.ForallBlocks.Select(b => b.Location))
            .Where(l => l.Line > header)
            .OrderBy(l => l.Line)
            .Select(l => tree.GetOffset(l) is var offset and >= 0 ? tree.FindToken(offset) : null)
            .FirstOrDefault();
        if (next is null)
        {
            if (function.Body is null
                || tree.FindNode(function.Body.Location, kind: SyntaxKind.Block)?.FirstToken() is not { Kind: TokenKind.LBrace } open
                || open.Location.Line <= header || !SyntaxEdits.StartsLine(open))
                return null;
            next = open;
        }
        var functionIndent = IndentationAt(tree, function.Location);
        var clauseIndent = function.Checks.Count > 0 && function.Checks[0].Location.Line > header
            ? IndentationAt(tree, function.Checks[0].Location)
            : functionIndent + "  ";
        return TextChange.Insert(SyntaxEdits.LineStart(next), $"{clauseIndent}rejects {rejection}{tree.Lines.LineBreak}");
    }

    private static string IndentationAt(SyntaxTree tree, SourceLocation location)
    {
        var offset = tree.GetOffset(location);
        return offset < 0 ? "" : SyntaxEdits.Indentation(tree.FindToken(offset));
    }

    private static bool IsName(string text) =>
        text.Length > 0 && (char.IsLetter(text[0]) || text[0] == '_') && text.All(c => char.IsLetterOrDigit(c) || c == '_');
}
