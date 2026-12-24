using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>The inputs that a <c>match</c> arm, a table row or a failed <c>check</c> takes, as far as constants, cases
/// and fields state them. The order operators read it to skip a pair that no input can take
/// (<see cref="Meet"/> is null). A form it does not read becomes <see cref="Unread"/>, which never rules out an
/// input and never covers one. A region that two decisions share can still be empty: it reads no type's own checks and
/// no condition around the decision.</summary>
internal abstract record DecisionRegion
{
    private DecisionRegion()
    {
    }

    private sealed record Everything : DecisionRegion;

    private sealed record Unread : DecisionRegion;

    private sealed record Numbers(Rational? Low, bool LowIn, Rational? High, bool HighIn) : DecisionRegion;

    /// <summary>One value as its source spells it. <paramref name="Spellings"/> holds where two texts can be one value,
    /// as two texts of one <c>Instant</c> can.</summary>
    private sealed record Constant(string Text, bool Spellings) : DecisionRegion;

    private sealed record Case(string Name, ImmutableArray<DecisionRegion> Payload) : DecisionRegion;

    private sealed record Parts(ImmutableDictionary<string, DecisionRegion> ByName) : DecisionRegion;

    public static readonly DecisionRegion All = new Everything();
    private static readonly DecisionRegion Unknown = new Unread();
    private static readonly ImmutableDictionary<string, DecisionRegion> NoParts =
        ImmutableDictionary.Create<string, DecisionRegion>(StringComparer.Ordinal);

    /// <summary>The inputs both regions can take, or null when no input is in both.</summary>
    public static DecisionRegion? Meet(DecisionRegion a, DecisionRegion b)
    {
        switch (a, b)
        {
            case (Everything, _): return b;
            case (_, Everything): return a;
            case (Numbers x, Numbers y): return Between(x, y);
            case (Constant x, Constant y): return x.Text == y.Text ? a : x.Spellings || y.Spellings ? Unknown : null;
            case (Case x, Case y):
            {
                if (!string.Equals(x.Name, y.Name, StringComparison.Ordinal)) return null;
                var payload = ImmutableArray.CreateBuilder<DecisionRegion>();
                for (var i = 0; i < Math.Max(x.Payload.Length, y.Payload.Length); i++)
                {
                    if (Meet(At(x.Payload, i), At(y.Payload, i)) is not { } both) return null;
                    payload.Add(both);
                }
                return new Case(x.Name, payload.ToImmutable());
            }
            case (Parts x, Parts y):
            {
                var parts = x.ByName;
                foreach (var pair in y.ByName)
                {
                    if (Meet(parts.TryGetValue(pair.Key, out var own) ? own : All, pair.Value) is not { } both) return null;
                    parts = parts.SetItem(pair.Key, both);
                }
                return new Parts(parts);
            }
            default: return Unknown;
        }
    }

    /// <summary>Whether every input of <paramref name="inner"/> is in <paramref name="outer"/>.</summary>
    public static bool Covers(DecisionRegion outer, DecisionRegion inner) => (outer, inner) switch
    {
        (Everything, _) => true,
        (Numbers x, Numbers y) => Reaches(x.Low, x.LowIn, y.Low, y.LowIn, 1) && Reaches(x.High, x.HighIn, y.High, y.HighIn, -1),
        (Constant x, Constant y) => x.Text == y.Text,
        (Case x, Case y) => string.Equals(x.Name, y.Name, StringComparison.Ordinal)
            && Enumerable.Range(0, Math.Max(x.Payload.Length, y.Payload.Length))
                .All(i => Covers(At(x.Payload, i), At(y.Payload, i))),
        (Parts x, _) => x.ByName.All(pair =>
            Covers(pair.Value, inner is Parts y && y.ByName.TryGetValue(pair.Key, out var part) ? part : All)),
        _ => false,
    };

    private static DecisionRegion At(ImmutableArray<DecisionRegion> payload, int index) =>
        index < payload.Length ? payload[index] : All;

    private static bool Reaches(Rational? outer, bool outerIn, Rational? inner, bool innerIn, int side)
    {
        if (outer is not { } limit) return true;
        if (inner is not { } bound) return false;
        var order = limit.CompareTo(bound) * side;
        return order < 0 || order == 0 && (outerIn || !innerIn);
    }

    private static Numbers? Between(Numbers a, Numbers b)
    {
        var (low, lowIn) = Reaches(a.Low, a.LowIn, b.Low, b.LowIn, 1) ? (b.Low, b.LowIn) : (a.Low, a.LowIn);
        var (high, highIn) = Reaches(a.High, a.HighIn, b.High, b.HighIn, -1) ? (b.High, b.HighIn) : (a.High, a.HighIn);
        if (low is { } from && high is { } to)
        {
            var order = from.CompareTo(to);
            if (order > 0 || order == 0 && !(lowIn && highIn)) return null;
        }
        return new Numbers(low, lowIn, high, highIn);
    }

    /// <summary>Reads the regions of one module's decisions.</summary>
    internal sealed class Reader(BoundModule hir)
    {
        /// <summary>The region of each arm of <paramref name="match"/>, and whether it states all of the arm's guard.
        /// Where the arms handle a call's rejections, an arm that takes the success value meets no arm that takes a
        /// rejection.</summary>
        public ImmutableArray<(DecisionRegion Region, bool Exact)> Arms(BoundMatch match) =>
            [.. match.Arms.Select(arm =>
            {
                var read = Row([arm.Pattern], arm.Guard);
                if (match.Handled is not { } handled || arm.Pattern is BoundWildcardPattern) return read;
                var takesValue = RejectionSites.ValueBinding(handled, arm.Pattern.Syntax) is not null
                    || RejectionSites.IsValueArm(handled, arm.Pattern.Syntax, hir.Analysis);
                return (new Case(takesValue ? "value" : "rejection", [read.Region]), read.Exact);
            })];

        /// <summary>The region of each row of <paramref name="table"/>.</summary>
        public ImmutableArray<(DecisionRegion Region, bool Exact)> Rows(BoundTable table) =>
            [.. table.Rows.Select(row => Row(row.Patterns, guard: null))];

        private (DecisionRegion Region, bool Exact) Row(ImmutableArray<BoundPattern> patterns, BoundExpr? guard)
        {
            var binders = patterns.SelectMany(pattern => HirWalk.DescendantsAndSelf(pattern)).OfType<BoundBinderPattern>()
                .Select(binder => binder.Name).ToImmutableHashSet(StringComparer.Ordinal);
            var (conditions, exact) = guard is null ? (NoParts, true) : Holds(guard, true);
            var bound = NoParts;
            var free = NoParts;
            foreach (var pair in conditions)
            {
                var dot = pair.Key.IndexOf('.');
                var head = dot < 0 ? pair.Key : pair.Key.Substring(0, dot);
                if (binders.Contains(pair.Key)) bound = bound.Add(pair.Key, pair.Value);
                else if (binders.Contains(head)) exact = false;
                else free = free.Add(pair.Key, pair.Value);
            }
            return (new Case("", [.. patterns.Select(pattern => Read(pattern, bound)), new Parts(free)]), exact);
        }

        /// <summary>The inputs on which <paramref name="condition"/> is false, and whether the region states all of
        /// them.</summary>
        public (DecisionRegion Region, bool Exact) Failing(BoundExpr condition)
        {
            var (conditions, exact) = Holds(condition, false);
            return (new Parts(conditions), exact);
        }

        private DecisionRegion Read(BoundPattern pattern, ImmutableDictionary<string, DecisionRegion> bound) => pattern switch
        {
            BoundWildcardPattern => All,
            BoundBinderPattern binder => bound.TryGetValue(binder.Name, out var stated) ? stated : All,
            BoundAsPattern named => Meet(Read(named.Inner, bound), Read(named.Binder, bound)) ?? Unknown,
            BoundLiteralPattern literal => Value(literal.Value, literal.Slot),
            BoundValuePattern value => Value(value.Value, value.Slot),
            BoundComparisonPattern comparison => Compared(comparison.Operator, comparison.Operand, comparison.Slot),
            BoundEnumPattern member => new Case(member.Member, []),
            BoundVariantPattern variant => new Case(variant.Variant, [.. variant.Payload.Select(field => Read(field, bound))]),
            BoundTypeCasePattern type => new Case(type.CaseType.Head, []),
            BoundSomePattern some => new Case("Some", [Read(some.Value, bound)]),
            BoundNonePattern => new Case("None", []),
            BoundRecordPattern { Scalar: null, Head: { } head } record =>
                new Case(LastName(head.Head), [Fields(record, bound)]),
            BoundRecordPattern { Scalar: null } record => Fields(record, bound),
            _ => Unknown,
        };

        private Parts Fields(BoundRecordPattern record, ImmutableDictionary<string, DecisionRegion> bound)
        {
            var parts = NoParts;
            foreach (var field in record.Fields)
                parts = parts.SetItem(string.Join(".", field.Path), Read(field.Pattern, bound));
            return new Parts(parts);
        }

        private static string LastName(string head) => head.Substring(head.LastIndexOf('.') + 1);

        private DecisionRegion Value(BoundExpr written, BoundType? slot) => ConstantOf(written) switch
        {
            Rational number => new Numbers(number, true, number, true),
            string text => new Constant(text, (slot ?? written.Type) is not { } type || hir.Analysis.BaseTypeName(type) is not ("String" or "Boolean")),
            _ => Unknown,
        };

        private DecisionRegion Compared(string op, BoundExpr operand, BoundType? slot)
        {
            if (ConstantOf(operand) is not Rational limit) return Unknown;
            var whole = slot is not null && hir.Analysis.BaseTypeName(slot) == "Integer" && limit.Denominator.IsOne;
            return op switch
            {
                "==" => new Numbers(limit, true, limit, true),
                "<" => whole ? new Numbers(null, false, limit - 1, true) : new Numbers(null, false, limit, false),
                "<=" => new Numbers(null, false, limit, true),
                ">" => whole ? new Numbers(limit + 1, true, null, false) : new Numbers(limit, false, null, false),
                ">=" => new Numbers(limit, true, null, false),
                _ => Unknown,
            };
        }

        private object? ConstantOf(BoundExpr written) => HirBinder.Unwrap(written) switch
        {
            BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } number => Rational.ParseExact(number.Value),
            BoundLiteral { Kind: LiteralKind.String or LiteralKind.Boolean } literal => literal.Value,
            BoundUnary { Operator: "-" } negated when ConstantOf(negated.Operand) is Rational number => -number,
            BoundConstReference { Symbol: BoundDeclarationSymbol constant } when hir.TryConstantValue(constant, out var value) => Plain(value),
            _ => null,
        };

        private static object? Plain(object? value) => value switch
        {
            EvaluatedAlias alias => Plain(alias.Value),
            long whole => (Rational)whole,
            BigInteger whole => new Rational(whole),
            decimal number => (Rational)number,
            Rational number => number,
            string text => text,
            bool truth => truth ? "true" : "false",
            _ => null,
        };

        // What the value `truth` of `condition` says about the values it names, and whether that is all it says.
        private (ImmutableDictionary<string, DecisionRegion> Conditions, bool Exact) Holds(BoundExpr condition, bool truth)
        {
            switch (HirBinder.Unwrap(condition))
            {
                case BoundUnary { Operator: "!" or "not" } negated:
                    return Holds(negated.Operand, !truth);
                case BoundBinary { Operator: "&&" or "||" } both when (both.Operator == "&&") == truth:
                {
                    var (left, leftExact) = Holds(both.Left, truth);
                    var (right, rightExact) = Holds(both.Right, truth);
                    var exact = leftExact && rightExact;
                    foreach (var pair in right)
                    {
                        // A condition that contradicts itself takes no input; the reader leaves that to the verifier.
                        if (Meet(left.TryGetValue(pair.Key, out var own) ? own : All, pair.Value) is { } met)
                            left = left.SetItem(pair.Key, met);
                        else
                            exact = false;
                    }
                    return (left, exact);
                }
                case BoundBinary { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } compared:
                {
                    var (named, op, constant) = ConstantOf(compared.Right) is not null
                        ? (compared.Left, compared.Operator, compared.Right)
                        : (compared.Right, Flipped(compared.Operator), compared.Left);
                    op = truth ? op : Negated(op);
                    if (NameOf(named) is not { } name || ConstantOf(constant) is not { } value) return (NoParts, false);
                    var region = op == "==" ? Value(constant, named.Type) : value is Rational ? Compared(op, constant, named.Type) : Unknown;
                    return region is Unread ? (NoParts, false) : (NoParts.Add(name, region), true);
                }
                case var name when NameOf(name) is { } flag && name.Type is { } type && hir.Analysis.BaseTypeName(type) == "Boolean":
                    return (NoParts.Add(flag, new Constant(truth ? "true" : "false", Spellings: false)), true);
                default:
                    return (NoParts, false);
            }
        }

        private static string? NameOf(BoundExpr written) => HirBinder.Unwrap(written) switch
        {
            BoundConstReference => null,
            BoundFieldReference field => field.Name,
            BoundReference reference => reference.Name,
            BoundPath path => string.Join(".", path.Parts),
            BoundMemberAccess access when NameOf(access.Object) is { } owner => owner + "." + access.Member,
            _ => null,
        };

        private static string Flipped(string op) => op switch
        {
            "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op,
        };

        private static string Negated(string op) => op switch
        {
            "<" => ">=", "<=" => ">", ">" => "<=", ">=" => "<", "==" => "!=", _ => "==",
        };
    }
}
