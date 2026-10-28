using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Judges every landing of a constant against its alias's checks without Z3
/// (#751), so <c>dotnet build</c> and the editor report a sure failure as
/// <see cref="DiagnosticCodes.SureLandingFailure"/>. A constant that fails a
/// check fails on every path, so a declared rejection does not excuse it: the
/// author writes <c>reject</c>.
/// <para>
/// A constant is a number (a literal, a negated one, or <c>+ - *</c> over
/// them) or a string literal. The arithmetic is the host's: <c>long</c> with
/// overflow checks for an <c>Integer</c> base and <c>decimal</c> for a
/// <c>Decimal</c> one, so a value and a bound compare as the emitted check
/// compares them. A string is read as the runtime reads it: <c>length</c>,
/// <c>contains</c>, <c>startsWith</c>, <c>endsWith</c> and <c>==</c>, all
/// ordinal, over a string with no surrogate pair (where <c>length</c> counts
/// code points and the host counts UTF-16 units, the judge does not guess). A
/// check this judge cannot evaluate (another call or member, a division)
/// leaves the landing to the proof gate, like any other value, a call over
/// constants among them.
/// </para>
/// </summary>
internal static class LandingConstantJudge
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var judged = new List<AstNode>();
        // A row's expectation is guarded where it is emitted: a value its alias
        // refuses fails the row, so it lands nowhere (probes 961, 989, 1092).
        // An input of a `rejects` row is the value the row expects the
        // boundary to refuse, as in an alias's own `(-1) rejects …` row.
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            if (!root.Expectation && !root.RejectsRowInput)
                Walk(root.Node, inComparison: false);
        return diagnostics;

        // `inComparison`: the node is an operand of `==` or `!=`, or an element
        // of a `Some(…)`, a list literal or a `List.Repeat(…)` in one. Such an
        // element takes the other operand's type, and TRULIC2094 already
        // refuses its conversion (AliasMixingAnalyzer), so it is not judged
        // again here. An explicit `Alias(value)` there still lands.
        // The walk is the landing walk's (LandingSites.Children): evaluated
        // positions only, so a pattern is never judged, and a handled-form
        // match lands nothing itself. Unlike LandingSites.In it enters a
        // lambda, because a constant fails there on every run too.
        void Walk(AstNode node, bool inComparison)
        {
            var handled = LandingSites.IsHandledMatch(node, analysis);
            if (!inComparison && !handled)
                foreach (var (alias, _) in LandingSites.ConversionLandingsAt(node, analysis))
                    Judge(node, alias);
            if (!handled && LandingSites.AliasCalled(node, analysis) is { } called)
                Judge(((CallExpr)node).Arguments[0], called.Alias);
            var elements = !handled
                && (node is BinaryExpr { Operator: "==" or "!=" } || (inComparison && TakesTheOtherSide(node)));
            foreach (var child in LandingSites.Children(node, analysis))
                Walk(child, elements);
        }

        void Judge(AstNode landed, TypeAliasDecl alias)
        {
            foreach (var leaf in ResultFlow.Leaves(landed))
                JudgeLeaf(leaf, alias);
        }

        void JudgeLeaf(AstNode value, TypeAliasDecl alias)
        {
            if (judged.Exists(seen => ReferenceEquals(seen, value)))
                return;
            var isDecimal = analysis.BaseTypeName(alias.BaseType) is "Decimal";
            if (ConstantOf(value, isDecimal) is not { } constant)
                return;
            foreach (var check in alias.Checks)
            {
                if (Evaluate(check.Condition, constant) is not bool holds)
                    return;
                if (holds)
                    continue;
                judged.Add(value);
                diagnostics.Add(Failure(value, constant, alias, check));
                return;
            }
        }
    }

    private static bool TakesTheOtherSide(AstNode node) =>
        node is ListExpr or SomeExpr
            or CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] } };

    /// <summary>Whether this judge decides <paramref name="value"/> at
    /// <paramref name="alias"/>: a constant every check of which it
    /// evaluates. Such a landing needs no proof: it passes, or the build
    /// reports it.</summary>
    internal static bool Judges(AstNode value, TypeAliasDecl alias, bool isDecimal)
    {
        if (ConstantOf(value, isDecimal) is not { } constant)
            return false;
        foreach (var check in alias.Checks)
        {
            if (Evaluate(check.Condition, constant) is not bool holds)
                return false;
            if (!holds)
                return true;
        }
        return true;
    }

    /// <summary>
    /// A constant the checks of <paramref name="alias"/> accept, as source
    /// text, or null where this judge finds none: the base type's zero, one
    /// and minus one, then each number a check names and its neighbours, then
    /// for a <c>String</c> each text a check names and a run of letters as
    /// long as each number a check names. A quick fix that needs a value of
    /// the alias writes it (#751).
    /// </summary>
    internal static string? AcceptedConstant(TypeAliasDecl alias, string baseType)
    {
        var at = alias.Location;
        var numbers = new List<string>();
        var texts = new List<string>();
        foreach (var check in alias.Checks)
            Gather(check.Condition);
        IEnumerable<string> candidates = baseType switch
        {
            "Integer" => IntegerSeeds.Concat(numbers
                .Select(n => long.TryParse(n, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) ? (long?)l : null)
                .Where(l => l is not null)
                .SelectMany(l => new[] { l!.Value, l.Value + 1, l.Value - 1 })
                .Select(l => l.ToString(CultureInfo.InvariantCulture))),
            "Decimal" => DecimalSeeds.Concat(numbers
                .Select(n => decimal.TryParse(n, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (decimal?)d : null)
                .Where(d => d is not null)
                .SelectMany(d => new[] { d!.Value, d.Value + 0.01m, d.Value - 0.01m, d.Value + 1m, d.Value - 1m })
                .Select(d => d.ToString(d == decimal.Truncate(d) ? "0.0" : "0.0###########################", CultureInfo.InvariantCulture))),
            "Boolean" => BooleanSeeds,
            _ => Array.Empty<string>(),
        };
        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            // A Boolean is no constant a landing is judged at (ConstantOf),
            // but a check still reads it.
            var constant = baseType is "Boolean"
                ? candidate == "true"
                : ConstantOf(Spelled(candidate, at), baseType is "Decimal");
            if (PassesAll(constant, alias) == true)
                return candidate;
        }
        if (baseType is not "String")
            return null;
        var lengths = numbers
            .Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
            .Where(i => i is > 0 and <= 64)
            .SelectMany(i => new[] { new string('a', i), new string('a', i + 1) });
        foreach (var text in texts.Prepend("").Concat(lengths).Distinct(StringComparer.Ordinal))
            if (!HasSurrogate(text) && text.IndexOfAny(Unwritable) < 0
                && Passes(new LiteralExpr(LiteralKind.String, text, at), alias, isDecimal: false) == true)
                return $"\"{text}\"";
        return null;

        void Gather(AstNode node)
        {
            if (node is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } number)
                numbers.Add(number.RawValue.Replace("_", ""));
            else if (node is UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated })
                numbers.Add("-" + negated.RawValue.Replace("_", ""));
            else if (node is LiteralExpr { Kind: LiteralKind.String } text)
                texts.Add(text.RawValue);
            foreach (var child in AstWalk.Children(node))
                Gather(child);
        }
    }

    private static readonly string[] IntegerSeeds = ["0", "1", "-1"];
    private static readonly string[] DecimalSeeds = ["0.0", "1.0", "-1.0"];
    private static readonly string[] BooleanSeeds = ["false", "true"];

    /// <summary>Characters a fallback text does not carry: a quote, an escape
    /// or an interpolation brace would need spelling, not copying.</summary>
    private static readonly char[] Unwritable = ['"', '\\', '\n', '\r', '\t', '{', '}'];

    /// <summary>A candidate's source text as the node the judge reads.</summary>
    private static AstNode Spelled(string candidate, SourceLocation at) => candidate switch
    {
        _ when candidate.StartsWith("-", StringComparison.Ordinal) => new UnaryExpr("-", Spelled(candidate[1..], at), at),
        _ => new LiteralExpr(candidate.IndexOf('.') >= 0 ? LiteralKind.Decimal : LiteralKind.Integer, candidate, at),
    };

    /// <summary>Whether <paramref name="value"/> passes every check of
    /// <paramref name="alias"/>: true or false where this judge decides it,
    /// null where it does not.</summary>
    internal static bool? Passes(AstNode value, TypeAliasDecl alias, bool isDecimal) =>
        PassesAll(ConstantOf(value, isDecimal), alias);

    private static bool? PassesAll(object? constant, TypeAliasDecl alias)
    {
        if (constant is null)
            return null;
        foreach (var check in alias.Checks)
        {
            if (Evaluate(check.Condition, constant) is not bool holds)
                return null;
            if (!holds)
                return false;
        }
        return true;
    }

    private static Diagnostic Failure(AstNode value, object constant, TypeAliasDecl alias, CheckClause check)
    {
        var rejection = RejectionSpelling(check, alias);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{Render(constant)} is not a valid {alias.Name}: it fails `{TrulicExpressionFormatter.Format(check.Condition)}`{named}. "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = $"{reject}land a value the check accepts.",
        };
    }

    /// <summary>The rejection a check names, as an author writes it:
    /// <c>WireId.OutOfRange</c> for an inline name, <c>Owner.Member</c> for a
    /// declared one. Null for a check that names none.</summary>
    internal static string? RejectionSpelling(CheckClause check, TypeAliasDecl alias) =>
        RejectionForms.Resolve(check.RejectsExpr) is not { } form
            ? null
            : form.Owner is null
                ? $"{alias.Name}.{form.Variant}"
                : $"{RejectionForms.LastSegment(form.Owner)}.{form.Variant}";

    // A constant is a long, a decimal or a string (ConstantOf).
    private static string Render(object value) => value is string text
        ? $"\"{CommonEmitter.EscapeStringLiteral(text)}\""
        : ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);

    /// <summary>The host value of a constant at a slot of the given base: a
    /// number (a literal, a negated one, or <c>+ - *</c> over them) or a
    /// string literal. Null for anything else, a call over constants among
    /// them, and for a constant the host cannot hold.</summary>
    internal static object? ConstantOf(AstNode node, bool isDecimal)
    {
        if (node is LiteralExpr { Kind: LiteralKind.String })
            return Evaluate(node, value: null) as string;
        var value = Evaluate(node, value: null);
        return value switch
        {
            long l when isDecimal => (decimal)l,
            long or decimal => value,
            _ => null,
        };
    }

    /// <summary>The host value of <paramref name="node"/> with <c>value</c>
    /// bound to <paramref name="value"/>: a <c>long</c>, a <c>decimal</c>, a
    /// <c>bool</c> or a <c>string</c>, or null where the judge does not read
    /// the form or the host would throw.</summary>
    private static object? Evaluate(AstNode node, object? value)
    {
        try
        {
            return node switch
            {
                LiteralExpr { Kind: LiteralKind.Integer } literal
                    when long.TryParse(literal.RawValue.Replace("_", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var l) => l,
                LiteralExpr { Kind: LiteralKind.Decimal } literal
                    when decimal.TryParse(literal.RawValue.Replace("_", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) => d,
                LiteralExpr { Kind: LiteralKind.Boolean } literal => literal.RawValue == "true",
                LiteralExpr { Kind: LiteralKind.String } literal when !HasSurrogate(literal.RawValue) => literal.RawValue,
                MemberAccessExpr { MemberName: "length" } member => Evaluate(member.Object, value) is string text
                    ? (long)text.Length
                    : null,
                CallExpr { Target: MemberAccessExpr member } call => StringMember(
                    member.MemberName, Evaluate(member.Object, value), call.Arguments, value),
                IdentifierExpr { Name: "value" } when value is not null => value,
                UnaryExpr { Operator: "-" } unary => Evaluate(unary.Operand, value) switch
                {
                    long l => checked(-l),
                    decimal d => -d,
                    _ => null,
                },
                UnaryExpr { Operator: "!" } unary => Evaluate(unary.Operand, value) is bool b ? !b : null,
                BinaryExpr { Operator: "&&" } and => Evaluate(and.Left, value) switch
                {
                    false => false,
                    true => Evaluate(and.Right, value) as bool?,
                    _ => null,
                },
                BinaryExpr { Operator: "||" } or => Evaluate(or.Left, value) switch
                {
                    true => true,
                    false => Evaluate(or.Right, value) as bool?,
                    _ => null,
                },
                BinaryExpr binary => Binary(binary.Operator, Evaluate(binary.Left, value), Evaluate(binary.Right, value)),
                _ => null,
            };
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>A string member the runtime reads the same way for a string
    /// with no surrogate pair (<c>TrulicString</c>): its length in code points
    /// and an ordinal search.</summary>
    private static object? StringMember(string member, object? receiver, IReadOnlyList<AstNode> arguments, object? value)
    {
        if (receiver is not string text)
            return null;
        if (arguments.Count == 0)
            return member == "length" ? (long)text.Length : null;
        if (arguments.Count != 1 || Evaluate(arguments[0], value) is not string other)
            return null;
        return member switch
        {
            "contains" => text.IndexOf(other, StringComparison.Ordinal) >= 0,
            "startsWith" => text.StartsWith(other, StringComparison.Ordinal),
            "endsWith" => text.EndsWith(other, StringComparison.Ordinal),
            _ => null,
        };
    }

    private static bool HasSurrogate(string text)
    {
        foreach (var c in text)
            if (char.IsSurrogate(c))
                return true;
        return false;
    }

    private static object? Binary(string op, object? left, object? right)
    {
        if (left is string ls && right is string rs)
            return op switch
            {
                "==" => string.Equals(ls, rs, StringComparison.Ordinal),
                "!=" => !string.Equals(ls, rs, StringComparison.Ordinal),
                _ => null,
            };
        if (left is bool lb && right is bool rb)
            return op switch { "==" => lb == rb, "!=" => lb != rb, _ => null };
        if (left is long ll && right is long rl)
            return op switch
            {
                "+" => checked(ll + rl),
                "-" => checked(ll - rl),
                "*" => checked(ll * rl),
                _ => Compare(op, ll.CompareTo(rl)),
            };
        if (left is long or decimal && right is long or decimal)
        {
            var ld = Convert.ToDecimal(left, CultureInfo.InvariantCulture);
            var rd = Convert.ToDecimal(right, CultureInfo.InvariantCulture);
            return op switch
            {
                "+" => ld + rd,
                "-" => ld - rd,
                "*" => ld * rd,
                _ => Compare(op, ld.CompareTo(rd)),
            };
        }
        return null;
    }

    private static object? Compare(string op, int order) => op switch
    {
        "==" => order == 0,
        "!=" => order != 0,
        "<" => order < 0,
        "<=" => order <= 0,
        ">" => order > 0,
        ">=" => order >= 0,
        _ => null,
    };
}
