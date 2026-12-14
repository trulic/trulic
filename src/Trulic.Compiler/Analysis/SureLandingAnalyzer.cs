using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Analysis;

/// <summary>Sure landing failures (<c>TRULIC2173</c>): a constant that fails a check of the alias or the record it
/// lands in fails on every path. The <see cref="CoreJudge"/> decides each landing on the Core-IR evaluator.</summary>
internal static class SureLandingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis, CoreJudge judge)
    {
        var diagnostics = new List<Diagnostic>();
        var judged = new HashSet<AstNode>(CoreInterpreter.ReferenceComparer<AstNode>.Instance);
        var rebuiltJudged = new HashSet<AstNode>(CoreInterpreter.ReferenceComparer<AstNode>.Instance);
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            if (!root.Expectation)
                Walk(root.Node, inComparison: false, aliases: !root.RejectsRowInput);
        foreach (var declaration in module.Declarations)
            JudgeDeclaration(declaration);
        return diagnostics;

        void JudgeDeclaration(AstNode declaration)
        {
            var (examples, transitions, fields) = declaration switch
            {
                ShapeDecl shape => (shape.Examples, shape.Transitions, shape.Fields),
                EntityDecl entity => (entity.Examples, entity.Transitions, entity.Fields),
                _ => (null, null, null),
            };
            if (fields is null)
                return;
            if (transitions is not null)
            {
                foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                    foreach (var arrow in entry.Arrows)
                        foreach (var rebuilt in LandingSites.RebuiltByArrow(arrow.WithUpdates, fields, analysis))
                            JudgeFields(rebuilt.Value, rebuilt.Value.Assignments.OfType<FieldAssignment>().ToList(),
                                rebuilt.Record, CoreJudge.TypeOf(rebuilt.Record.Declaration, rebuilt.Declaring),
                                $"`{Excerpt(rebuilt.Value)}`, which `{entry.Name}`'s `with {{ … }}` rebuilds,");
            }
            if (CheckedType.OfRecord(declaration) is not { Checks.Count: > 0 } record)
                return;
            var type = CoreJudge.TypeOf(declaration, module);
            foreach (var example in examples ?? [])
                JudgeFields(example, example.Assignments, record, type, $"example `{example.Name}`");
            if (transitions is null)
                return;
            if (transitions.InitRecord is { Count: > 0 } seed)
                JudgeFields(seed[0], seed, record, type, "the `init { … }` seed");
            foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                foreach (var arrow in entry.Arrows)
                    if (arrow.WithUpdates.Count > 0)
                        JudgeFields(arrow.WithUpdates[0], arrow.WithUpdates, record, type, $"`{entry.Name}`'s `with {{ … }}`");
        }

        void JudgeFields(AstNode at, IReadOnlyList<FieldAssignment> fields, CheckedType record, BoundType type, string what)
        {
            if (record.Checks.Count == 0 || judged.Contains(at))
                return;
            if (judge.Record(type, fields, module) is not { Failed: { } failed })
                return;
            judged.Add(at);
            diagnostics.Add(RecordFailure(at, what, failed));
        }

        void Walk(AstNode node, bool inComparison, bool aliases)
        {
            var handled = LandingSites.IsHandledMatch(node, analysis);
            if (aliases && !inComparison && !handled)
                foreach (var (alias, declaring) in LandingSites.ConversionLandingsAt(node, analysis))
                    Judge(node, alias, declaring);
            if (aliases && !handled && LandingSites.AliasCalled(node, analysis) is { } called)
                Judge(((CallExpr)node).Arguments[0], called.Alias, called.Declaring);
            switch (node)
            {
                case ConstructExpr construct when analysis.Facts.TypeOf(construct) is { } built
                    && LandingSites.RecordLandingAt(construct, analysis) is { Record.Checks.Count: > 0 } landing:
                    JudgeFields(construct, construct.Assignments, landing.Record, built, $"`{Excerpt(construct)}`");
                    break;
                case WithExpr with when analysis.Facts.TypeOf(with.Base) is { } copied
                    && LandingSites.RecordLandingAt(with, analysis) is { Record.Checks.Count: > 0 } landing:
                    JudgeFields(with, with.Assignments.OfType<FieldAssignment>().ToList(), landing.Record, copied, $"`{Excerpt(with)}`");
                    break;
            }
            if (node is WithExpr rebuilding && rebuiltJudged.Add(rebuilding))
            {
                foreach (var rebuilt in LandingSites.RebuiltAt(rebuilding, analysis))
                    JudgeFields(rebuilt.Value, rebuilt.Value.Assignments.OfType<FieldAssignment>().ToList(), rebuilt.Record,
                        CoreJudge.TypeOf(rebuilt.Record.Declaration, rebuilt.Declaring), $"`{Excerpt(rebuilt.Value)}`");
            }
            var elements = !handled
                && (node is BinaryExpr { Operator: "==" or "!=" } || (inComparison && TakesTheOtherSide(node)));
            foreach (var child in LandingSites.Children(node, analysis))
                Walk(child, elements, aliases);
        }

        void Judge(AstNode landed, TypeAliasDecl alias, ModuleDecl declaring)
        {
            if (alias.Checks.Count == 0)
                return;
            foreach (var leaf in ResultFlow.Leaves(landed))
            {
                if (judged.Contains(leaf) || judge.Alias(alias, leaf, module, declaring) is not { Failed: { } failed } judgement)
                    continue;
                judged.Add(leaf);
                diagnostics.Add(Failure(leaf, judgement.Constant, failed));
            }
        }
    }

    private static bool TakesTheOtherSide(AstNode node) =>
        node is ListExpr or SomeExpr
            or CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] } };

    /// <summary>Whether the build decides <paramref name="value"/>, written in <paramref name="module"/>, as it lands
    /// in <paramref name="type"/>: the landing passes or fails on every path, so the gate does not prove it.</summary>
    internal static bool Decides(AstNode value, CheckedType type, ModuleDecl module, ModuleAnalysis analysis)
    {
        var judge = CoreJudge.For(analysis);
        if (type.Alias is { } alias)
            return judge.Alias(alias, value, module) is not null;
        var (fields, built) = value switch
        {
            ConstructExpr construct => (construct.Assignments, analysis.Facts.TypeOf(construct)),
            WithExpr with => (with.Assignments.OfType<FieldAssignment>().ToList(), analysis.Facts.TypeOf(with.Base)),
            _ => ((IReadOnlyList<FieldAssignment>?)null, null),
        };
        if (fields is null)
            return false;
        return (built is not null ? judge.Record(built, fields, module) : judge.Record(type.Declaration, fields, module)) is not null;
    }

    /// <summary>A constant of <paramref name="alias"/>'s base that every check of the alias accepts, written as
    /// Trulic source; null when no candidate the checks' own numbers and texts suggest passes.</summary>
    internal static string? AcceptedConstant(Hir.BoundTypeAliasDecl alias, ModuleAnalysis analysis) =>
        AcceptedConstant(alias.Written, analysis);

    internal static string? AcceptedConstant(TypeAliasDecl alias, ModuleAnalysis analysis)
    {
        var judge = CoreJudge.For(analysis);
        var baseType = analysis.BaseTypeName(alias.BaseType);
        var numbers = new List<string>();
        var texts = new List<string>();
        foreach (var check in alias.Checks)
            Gather(check.Condition);
        IEnumerable<(string Written, object Value)> candidates = baseType switch
        {
            "Integer" => IntegerSeeds.Concat(numbers
                    .Select(n => long.TryParse(n, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) ? (long?)l : null)
                    .OfType<long>()
                    .SelectMany(l => new[] { l, l + 1, l - 1 }))
                .Select(l => (l.ToString(CultureInfo.InvariantCulture), (object)l)),
            "Decimal" => DecimalSeeds.Concat(numbers
                    .Select(n => decimal.TryParse(n, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (decimal?)d : null)
                    .OfType<decimal>()
                    .SelectMany(d => new[] { d, d + 0.01m, d - 0.01m, d + 1m, d - 1m }))
                .Select(d => (d.ToString(d == decimal.Truncate(d) ? "0.0" : "0.0###########################", CultureInfo.InvariantCulture), (object)d)),
            "Rational" => DecimalSeeds.Select(d => d.ToString("0.0", CultureInfo.InvariantCulture))
                .Concat(numbers)
                .Select(n => (n, (object)Rational.ParseExact(n))),
            "Boolean" => [("false", false), ("true", true)],
            "String" => texts.Prepend("")
                .Concat(numbers
                    .Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
                    .Where(i => i is > 0 and <= 64)
                    .SelectMany(i => new[] { new string('a', i), new string('a', i + 1) }))
                .Where(text => !text.Any(char.IsSurrogate) && text.IndexOfAny(Unwritable) < 0)
                .Select(text => ($"\"{text}\"", (object)text)),
            _ => [],
        };
        var tried = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
            if (tried.Add(candidate.Written) && judge.Alias(alias, candidate.Value) is { Failed: null })
                return candidate.Written;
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

    private static readonly long[] IntegerSeeds = [0, 1, -1];
    private static readonly decimal[] DecimalSeeds = [0.0m, 1.0m, -1.0m];

    private static readonly char[] Unwritable = ['"', '\\', '\n', '\r', '\t', '{', '}'];

    private static Diagnostic Failure(AstNode value, object? constant, CoreFailedCheck failed)
    {
        var rejection = RejectionForms.Spelling(failed.Check.Written, failed.Owner);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{Render(constant) ?? $"`{Excerpt(value)}`"} is not a valid {failed.Owner}: it fails `{TrulicExpressionFormatter.Format(failed.Check.Written.Condition)}`{named}. "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = $"{reject}land a value the check accepts.",
        };
    }

    private static Diagnostic RecordFailure(AstNode at, string what, CoreFailedCheck failed)
    {
        var rejection = RejectionForms.Spelling(failed.Check.Written, failed.Owner);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{what} is not a valid {failed.Owner}: it fails `{TrulicExpressionFormatter.Format(failed.Check.Written.Condition)}`{named}. "
            + "The fields it sets fail on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            at.Location)
        {
            Help = $"{reject}build a {failed.Owner} its checks accept.",
        };
    }

    private static string Excerpt(AstNode node)
    {
        var text = TrulicExpressionFormatter.Format(node).Replace("\r\n", " ").Replace('\n', ' ');
        return text.Length <= 80 ? text : text[..77] + "...";
    }

    /// <summary>Whether an example or an <c>init { … }</c> seed of <paramref name="owner"/> is read in the build's row
    /// run: the build does not decide the checks of its record from <paramref name="fields"/>, or a field builds a
    /// checked record.</summary>
    internal static bool NeedsRunJudgement(
        AstNode owner, ModuleDecl module, IReadOnlyList<FieldAssignment> fields, ModuleAnalysis? analysis)
    {
        if (CheckedType.OfRecord(owner) is { Checks.Count: > 0 }
            && (analysis is null || CoreJudge.For(analysis).Record(CoreJudge.TypeOf(owner, module), fields, module) is null))
            return true;
        return fields.Any(field => BuildsCheckedRecord(field.Value, analysis));
    }

    private static bool BuildsCheckedRecord(AstNode node, ModuleAnalysis? analysis) =>
        node switch
        {
            ConstructExpr construct when analysis?.ConstructType(construct.Type) is { } bound
                && analysis.RecordOf(bound) is not null => true,
            WithExpr => true,
            _ => AstWalk.Children(node).Any(child => BuildsCheckedRecord(child, analysis)),
        };

    /// <summary>A constant as a diagnostic writes it, or null for a value it writes as its source.</summary>
    private static string? Render(object? value) => value switch
    {
        string text => $"\"{CSharpSpelling.EscapeStringLiteral(text)}\"",
        Rational rational => RenderRational(rational),
        long or decimal => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string RenderRational(Rational value)
    {
        try { return value.ToDecimalExact().ToString(CultureInfo.InvariantCulture); }
        catch (OverflowException) { return value.ToString(); }
        catch (InvalidOperationException) { return value.ToString(); }
    }
}
