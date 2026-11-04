using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Formatting;

namespace Trulic.Lsp.Refactoring;

/// <summary>
/// The quick fixes on an unproven landing, TRULIC3020 (#751, R2.6), read from
/// the message the landing gate writes (<c>LandingProofGenerator</c>), at an
/// alias or at a record (whose landing has no handling form):
/// <list type="bullet">
///   <item>Declare the rejection: add the check's rejection to the function's
///   <c>rejects</c> clause and a verify row that witnesses it, from the
///   counterexample Z3 found.</item>
///   <item>Handle it: wrap the value in <c>match Alias(value)</c>, whose
///   rejection arm returns a value the alias's checks accept, for the author
///   to replace.</item>
/// </list>
/// The remedies the error lists first (an alias-typed parameter, a guard)
/// change what the function means, so they stay with the author.
/// </summary>
internal static class LandingQuickFixes
{
    /// <summary>A fix: its title and its replacements, in LSP coordinates.</summary>
    internal sealed record Fix(string Title, IReadOnlyList<VerifyRowInsertion.Edit> Edits);

    /// <summary>What the message says: the value as written, the alias, the
    /// rejection of the failing check, and the counterexample's inputs.</summary>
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

    // An arrow's update (S6b) is no value a function lands: its remedies are
    // the arrow's own `when` or `check … rejects`, which stay with the author.
    private static readonly Regex Arrow = new(
        @"^(?:cannot prove that )?`[A-Za-z_][A-Za-z0-9_]*`'s `",
        RegexOptions.CultureInvariant);

    private static readonly Regex Input = new(
        @"(?<name>[A-Za-z_][A-Za-z0-9_]*) = (?<value>[^,]+)",
        RegexOptions.CultureInvariant);

    /// <summary>The reading of a TRULIC3020 message, or null for any other
    /// text. Only the first line is read: the editor's message carries the
    /// remedies after it.</summary>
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

    /// <summary>
    /// Declare the rejection and witness it: <c>rejects R</c> (or <c>| R</c>
    /// on the clause the function has) and the row <c>(inputs) rejects R</c>.
    /// Null without a rejection, or without a value for every parameter.
    /// </summary>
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

    /// <summary>
    /// Handle the rejection where the value lands: <c>match Alias(value)</c>
    /// with the rejection's arm and an arm that keeps the valid value. The
    /// rejection arm returns a constant the alias's checks accept
    /// (<see cref="LandingConstantJudge.AcceptedConstant"/>), which the author
    /// replaces; a fallback the checks refuse would be a sure failure
    /// (TRULIC2173). Null where no such constant is found, or where the source
    /// at the diagnostic is not the value as written.
    /// </summary>
    public static Fix? WrapInMatch(
        string source, ModuleDecl module, int line, int column, Reading reading)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Rejection is not { } rejection
            || module.Declarations.OfType<TypeAliasDecl>().FirstOrDefault(a => a.Name == reading.Alias) is not { } alias
            || LandingConstantJudge.AcceptedConstant(alias, alias.BaseType.Name) is not { } fallback)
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

    /// <summary>The edit that declares <paramref name="rejection"/>: one more
    /// channel on a one-line clause, or a new clause line before the
    /// function's first clause or body.</summary>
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
