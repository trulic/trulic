using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Formatting;

namespace Trulic.Lsp.Refactoring;

internal static class LandingQuickFixes
{
    internal sealed record Fix(string Title, IReadOnlyList<VerifyRowInsertion.Edit> Edits);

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

    public static Fix? DeclareRejection(
        string source, IReadOnlyList<Token> tokens, FunctionDecl function, Reading reading)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tokens);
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
        var lines = source.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (Clause(lines, tokens, function, rejection, Formatter.DetectNewline(source)) is not { } clause)
            return null;
        var row = $"({string.Join(", ", arguments)}) rejects {rejection}";
        if (VerifyRowInsertion.For(source, tokens, function, row) is not { } witness)
            return null;
        return new Fix(
            $"Declare `rejects {rejection}` on {function.Name} and add the row `{row}`",
            [clause, witness]);
    }

    public static Fix? WrapInMatch(
        string source, ModuleDecl module, int line, int column, Reading reading)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Rejection is not { } rejection
            || module.Declarations.OfType<TypeAliasDecl>().FirstOrDefault(a => a.Name == reading.Alias) is not { } alias
            || SureLandingAnalyzer.AcceptedConstant(alias, ModuleAnalysis.Build(module)) is not { } fallback)
            return null;
        var lines = source.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (line < 1 || line > lines.Count)
            return null;
        var text = lines[line - 1];
        var start = column - 1;
        if (start < 0 || start + reading.Expression.Length > text.Length
            || !string.Equals(text.Substring(start, reading.Expression.Length), reading.Expression, StringComparison.Ordinal))
            return null;
        var indent = text[..(text.Length - text.TrimStart(' ', '\t').Length)];
        var newline = Formatter.DetectNewline(source);
        var wrapped = $"match {alias.Name}({reading.Expression}) {{{newline}"
            + $"{indent}  {rejection} => {fallback}{newline}"
            + $"{indent}  landed => landed{newline}"
            + $"{indent}}}";
        return new Fix(
            $"Handle `{rejection}`: wrap `{reading.Expression}` in `match {alias.Name}(…)`",
            [new VerifyRowInsertion.Edit(line - 1, start, line - 1, start + reading.Expression.Length, wrapped)]);
    }

    private static VerifyRowInsertion.Edit? Clause(
        List<string> lines, IReadOnlyList<Token> tokens, FunctionDecl function, string rejection, string newline)
    {
        string LineAt(int line) => line >= 1 && line <= lines.Count ? lines[line - 1] : "";
        if (function.RejectsClauseLocation is { } existing)
        {
            var clauseLine = LineAt(existing.Line);
            if (!clauseLine.TrimStart().StartsWith("rejects", StringComparison.Ordinal))
                return null;
            var end = clauseLine.TrimEnd().Length;
            return new VerifyRowInsertion.Edit(existing.Line - 1, end, existing.Line - 1, end, $" | {rejection}");
        }
        var header = function.Location.Line;
        var next = function.Checks.Select(c => c.Location.Line)
            .Concat(function.VerifyBlocks.Select(b => b.Location.Line))
            .Concat(function.ForallBlocks.Select(b => b.Location.Line))
            .Where(l => l > header)
            .DefaultIfEmpty(int.MaxValue)
            .Min();
        if (next == int.MaxValue)
        {
            if (function.Body is null)
                return null;
            var open = tokens.FirstOrDefault(t => t.Kind == TokenKind.LBrace
                && t.Line == function.Body.Location.Line && t.Column == function.Body.Location.Column);
            var bodyLine = LineAt(function.Body.Location.Line);
            if (open is null || open.Line <= header || bodyLine.TrimStart().Length == 0 || bodyLine.TrimStart()[0] != '{')
                return null;
            next = open.Line;
        }
        var functionIndent = Indentation(LineAt(header));
        var clauseIndent = function.Checks.Count > 0 && function.Checks[0].Location.Line > header
            ? Indentation(LineAt(function.Checks[0].Location.Line))
            : functionIndent + "  ";
        return new VerifyRowInsertion.Edit(next - 1, 0, next - 1, 0, $"{clauseIndent}rejects {rejection}{newline}");
    }

    private static bool IsName(string text) =>
        text.Length > 0 && (char.IsLetter(text[0]) || text[0] == '_') && text.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string Indentation(string line) => line[..(line.Length - line.TrimStart(' ', '\t').Length)];
}
