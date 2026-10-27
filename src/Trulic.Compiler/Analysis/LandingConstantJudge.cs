using System;
using System.Collections.Generic;
using System.Globalization;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Judges every landing of a numeric constant against its alias's checks
/// without Z3 (#751), so <c>dotnet build</c> and the editor report a sure
/// failure as <see cref="DiagnosticCodes.SureLandingFailure"/>. A constant that
/// fails a check fails on every path, so a declared rejection does not excuse
/// it: the author writes <c>reject</c>.
/// <para>
/// The arithmetic is the host's: <c>long</c> with overflow checks for an
/// <c>Integer</c> base and <c>decimal</c> for a <c>Decimal</c> one, so a value
/// and a bound compare as the emitted check compares them. A check this judge
/// cannot evaluate (a call, a member, a division) leaves the landing to the
/// proof gate. Any other constant (a string, <c>Bytes.FromHex</c>) is judged
/// by running the emitted check, never here.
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
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
            if (!root.Expectation && !root.RejectsRowInput)
                Walk(root.Node, inComparison: false);
        return diagnostics;

        // `inComparison`: the node is an operand of `==` or `!=`, or an element
        // of a `Some(…)`, a list literal or a `List.Repeat(…)` in one. Such an
        // element takes the other operand's type, and TRULIC2094 already
        // refuses its conversion (AliasMixingAnalyzer), so it is not judged
        // again here. An explicit `Alias(value)` there still lands.
        void Walk(AstNode node, bool inComparison)
        {
            if (node is MatchExpr { Subject: CallExpr subject } match
                && LandingSites.IsHandledAliasCall(subject, analysis))
            {
                foreach (var argument in subject.Arguments)
                    Walk(argument, inComparison: false);
                foreach (var child in AstWalk.Children(match))
                    if (!ReferenceEquals(child, subject))
                        Walk(child, inComparison: false);
                return;
            }

            if (!inComparison)
                foreach (var (alias, _) in LandingSites.ConversionLandingsAt(node, analysis))
                    Judge(node, alias);
            if (node is CallExpr { Arguments: [var landed] } call
                && analysis.AliasCall(call.Target) is { } plan
                && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } called })
                Judge(landed, called);
            var elements = node is BinaryExpr { Operator: "==" or "!=" }
                || (inComparison && TakesTheOtherSide(node));
            foreach (var child in AstWalk.Children(node))
                Walk(child, elements);
        }

        void Judge(AstNode landed, TypeAliasDecl alias)
        {
            foreach (var leaf in LandingSites.ResultLeaves(landed))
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
    /// <paramref name="alias"/>: a numeric constant every check of which it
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

    private static string Render(object value) => value switch
    {
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>The host value of a numeric constant at a slot of the given
    /// base: a literal, a negated one, or <c>+ - *</c> over them. Null for
    /// anything else, and for a constant the host cannot hold.</summary>
    internal static object? ConstantOf(AstNode node, bool isDecimal)
    {
        var value = Evaluate(node, value: null);
        return value switch
        {
            long l when isDecimal => (decimal)l,
            long or decimal => value,
            _ => null,
        };
    }

    /// <summary>The host value of <paramref name="node"/> with <c>value</c>
    /// bound to <paramref name="value"/>: a <c>long</c>, a <c>decimal</c> or a
    /// <c>bool</c>, or null where the judge does not read the form or the host
    /// would throw.</summary>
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

    private static object? Binary(string op, object? left, object? right)
    {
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
