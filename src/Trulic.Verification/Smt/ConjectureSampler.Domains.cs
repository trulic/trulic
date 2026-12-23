using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    // One axis may itself be a product. A truncated axis can supply examples but cannot certify exhaustion.
    private const int AxisLimit = RecordDrawBudget;

    private sealed record Axis(object[] Values, bool Finite, Func<object, bool> Fits, Func<Random, bool, object>? Draw = null)
    {
        [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
        public object Pick(Random random, bool retry) => Draw is null || random.Next(4) == 0
            ? Values[random.Next(Values.Length)] : Draw(random, retry);
    }

    private static object[] DrawTuple(Axis[] axes, Random random, bool retry)
    {
        var tuple = new object[axes.Length];
        for (var i = 0; i < axes.Length; i++) tuple[i] = axes[i].Pick(random, retry);
        return tuple;
    }

    // Build the control without the rule's literals, examples, comparison targets or solver hints.
    internal sealed class IndependentInputs
    {
        private readonly Axis[] _axes;

        private IndependentInputs(Axis[] axes, int capacity)
        {
            _axes = axes;
            Capacity = capacity;
        }

        internal static readonly IndependentInputs Unavailable = new([], 0);
        internal int Capacity { get; }
        internal object[] Draw(Random random, bool retry) => DrawTuple(_axes, random, retry);

        internal static IndependentInputs For(BoundFunctionDecl function, BoundModule module, BoundForall? claim, int assertion)
        {
            if (!Supported(function, module) || claim?.Bindings.Any(b => b.UsedAtTwoTypes) == true
                || HostInAssertion(module, claim, assertion) is not null) return Unavailable;
            var parameters = claim is null
                ? function.Parameters.Select(p => (p.Name, Type: p.Type.Type))
                : claim.Bindings.Select(b => (b.Name, b.Type));
            var axes = new List<Axis>();
            foreach (var (name, type) in parameters)
            {
                if (type is null || Domain(type, module, 0, EquivalenceSeeds.None, name, null) is not { Values.Length: > 0 } axis)
                    return Unavailable;
                axes.Add(axis);
            }
            var size = axes.All(axis => axis.Finite) ? Population(axes.Select(a => a.Values).ToArray()) : null;
            return new([.. axes], (int)Math.Min(int.MaxValue, size ?? int.MaxValue));
        }
    }

    private static long? Population(IReadOnlyList<object[]> axes)
    {
        long count = 1;
        foreach (var axis in axes)
        {
            if (axis.Length == 0) return 0;
            if (count > long.MaxValue / axis.Length) return null;
            count *= axis.Length;
        }
        return count;
    }

    private static object[] TupleAt(object[][] axes, long index)
    {
        var tuple = new object[axes.Length];
        FillTuple(axes, index, tuple);
        return tuple;
    }

    private static void FillTuple(IReadOnlyList<object[]> axes, long index, object[] tuple)
    {
        for (var i = 0; i < axes.Count; i++)
        {
            tuple[i] = axes[i][index % axes[i].Length];
            index /= axes[i].Length;
        }
    }

    private static Axis Product(Axis[] axes, Func<object[], object> make, Func<object, bool> fits)
    {
        var values = axes.Select(axis => axis.Values).ToArray();
        var size = Population(values);
        var finite = size is <= AxisLimit && axes.All(a => a.Finite);
        var tuples = finite ? Enumerable.Range(0, (int)size!.Value).Select(i => TupleAt(values, i))
            : Neighbours(values).Take(AxisLimit);
        return new Axis([.. tuples.Select(make)], finite, fits, (random, retry) => make(DrawTuple(axes, random, retry)));
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Func<Random, bool, object> IntegerDraws(IReadOnlyList<BoundCheck> checks, TargetSet? targets,
        string slot, BoundModule hir)
    {
        static object AnyInteger(Random random, bool retry) => !retry && random.Next(2) == 0
            ? Generators["Integer"].Random(random) : new BigInteger(random.NextInt64(long.MinValue, long.MaxValue));

        if (checks.Count == 0 && targets?.Filter is null) return AnyInteger;
        // The limits suggest useful intervals. Only the checks and filter can admit an input.
        var points = new SortedSet<long>();
        foreach (var check in checks)
            foreach (var expression in HirWalk.DescendantsAndSelf(check.Condition).OfType<BoundExpr>())
                if (expression is BoundLiteral or BoundUnary or BoundConstReference) Add(expression);
        if (targets?.Filter is { } filter)
            foreach (var test in HirWalk.DescendantsAndSelf(filter).OfType<BoundBinary>())
                if (ComparedWith(test, slot) is { } pair) Add(pair.Bound);
        if (points.Count < 2) return AnyInteger;
        var limits = points.ToArray();
        return (random, retry) =>
        {
            if (retry || random.Next(4) == 0) return AnyInteger(random, retry);
            var i = random.Next(limits.Length - 1);
            return new BigInteger(random.NextInt64(limits[i], limits[i + 1]));
        };

        void Add(BoundExpr bound)
        {
            var value = Threshold(bound, hir, targets);
            if (value is null || !IsExactNumber(value)) return;
            var number = ToRational(value);
            if (number.Denominator.IsOne && number >= long.MinValue && number <= long.MaxValue)
                points.Add((long)number.Numerator);
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Axis? Domain(BoundType type, BoundModule hir, int depth, EquivalenceSeeds seeds,
        string slot, TargetSet? targets, IReadOnlyList<BoundCheck>? checks = null)
    {
        var analysis = hir.Analysis;
        if (depth > MaxRecordDepth || analysis.ResolveBaseType(type) is not { } resolved) return null;
        var basis = resolved.Base;
        if (basis.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" })
            return new Axis([false, true], true, value => value is bool);
        if (basis.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && basis.TypeArguments.Count == 1)
        {
            if (Domain(basis.TypeArguments[0], hir, depth + 1, seeds, slot, null) is not { } element) return null;
            var lists = new List<object> { Array.Empty<object>() };
            foreach (var item in element.Values.Take(AxisLimit / MaxDrawnListLength))
                for (var length = 1; length <= MaxDrawnListLength; length++)
                    lists.Add(Enumerable.Repeat(item, length).ToArray());
            return new Axis([.. lists], false, value => value is IList and IReadOnlyList<object> list
                && list.All(element.Fits), (random, retry) => Enumerable.Range(0, random.Next(MaxDrawnListLength + 1))
                    .Select(_ => element.Pick(random, retry)).ToArray());
        }
        if (basis.Identity is BoundTypeIdentity.BuiltIn builtin)
        {
            if (GenFor(type, hir, depth, seeds).Gen is ScalarGen scalar)
            {
                IReadOnlyList<BoundCheck> constraints = checks is { Count: > 0 }
                    ? [.. scalar.AliasChecks, .. checks] : scalar.AliasChecks;
                var boundaries = checks is { Count: > 0 }
                    ? EquivalenceBoundaries(scalar.BaseType, constraints, seeds) : scalar.Boundaries;
                return new Axis([.. boundaries], false, value => builtin.Name switch
                {
                    "Integer" => value is BigInteger n && n >= long.MinValue && n <= long.MaxValue,
                    "Decimal" => value is decimal,
                    "Rational" => value is Rational,
                    _ => false,
                }, builtin.Name == "Integer" ? IntegerDraws(constraints, targets, slot, hir)
                    : (random, _) => Generators[scalar.BaseType].Random(random));
            }
            if (builtin.Name == "String" && analysis.AliasChecksOf(type).Count != 0)
                return TextDomain(hir.Checks(analysis.AliasChecksOf(type)), seeds);
            return null;
        }
        if (analysis.ResolvedDeclarationOf(basis) is not { } found) return null;
        var owner = hir.Declaring(found.Module);
        switch (owner.Node(found.Declaration))
        {
            case BoundRecordDecl record:
            {
                var fields = new List<Axis>();
                IReadOnlyList<BoundCheck> fieldChecks = checks is { Count: > 0 }
                    ? [.. checks, .. record.Checks] : record.Checks;
                foreach (var field in record.Fields)
                {
                    var path = slot + "." + field.Name;
                    if (analysis.MemberTypeOf(basis, field.Name) is not { } fieldType
                        || Domain(fieldType, hir, depth + 1, seeds, path, targets, fieldChecks) is not { } axis) return null;
                    var ordered = Targets(path, fieldType, hir, targets, axis);
                    fields.Add(axis with { Values = axis.Finite ? ordered.Distinct().ToArray() : ordered });
                }
                var names = record.Fields.Select(f => f.Name).ToArray();
                var equality = EqualityFieldsOf(record);
                return Product([.. fields], tuple => new RecordValue(record.Name,
                    names.Zip(tuple).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal), equality),
                    value => value is RecordValue r && r.TypeName == record.Name && r.Fields.Count == fields.Count
                        && names.Select((name, i) => r.Fields.TryGetValue(name, out var item) && fields[i].Fits(item)).All(ok => ok));
            }
            case BoundEnumDecl enumeration:
            {
                var values = enumeration.Members.Select(m => (object)new VariantValue(enumeration.Name, m.Name)).ToArray();
                return new Axis(values, true, values.Contains);
            }
            case BoundUnionDecl { TypeParameters.Length: 0, TypeCases.Length: 0 } union:
            {
                var cases = new Dictionary<string, Axis>(StringComparer.Ordinal);
                foreach (var variant in union.Variants)
                {
                    var fields = new List<Axis>();
                    foreach (var field in variant.Fields)
                    {
                        if (field.Type.Type is not { } fieldType
                            || Domain(fieldType, owner, depth + 1, seeds, field.Name, null) is not { } axis) return null;
                        fields.Add(axis);
                    }
                    cases.Add(variant.Name, Product([.. fields],
                        tuple => new VariantValue(union.Name, variant.Name, tuple.Length == 0 ? null : tuple),
                        value => value is VariantValue v && (v.Payload?.Count ?? 0) == fields.Count
                            && fields.Select((f, i) => f.Fits(v.Payload![i])).All(ok => ok)));
                }
                var variants = cases.Values.ToArray();
                return new Axis([.. variants.SelectMany(c => c.Values)], variants.All(c => c.Finite),
                    value => value is VariantValue v && v.Union == union.Name
                        && cases.TryGetValue(v.Variant, out var axis) && axis.Fits(value),
                    (random, retry) => variants[random.Next(variants.Length)].Pick(random, retry));
            }
            default:
                return null;
        }
    }

    private static Axis? TextDomain(IReadOnlyList<BoundCheck> checks, EquivalenceSeeds seeds)
    {
        var values = StringBoundaries(seeds).ToList();
        foreach (var check in checks)
            if (!Lengths(HirBinder.Unwrap(check.Condition))) return null;
        return new Axis([.. values], false, value => value is string);

        bool Lengths(BoundExpr condition)
        {
            if (condition is BoundBinary { Operator: "&&" } both)
                return Lengths(HirBinder.Unwrap(both.Left)) && Lengths(HirBinder.Unwrap(both.Right));
            if (condition is not BoundBinary { Operator: "==" or "<" or "<=" or ">" or ">=" } bound
                || HirBinder.Unwrap(bound.Left) is not (BoundMemberAccess { Member: "Length" }
                    or BoundPath { Parts: [_, "Length"] })
                || SignedNumeral(bound.Right) is not { } length || length < 0 || length > AxisLimit
                || length != decimal.Truncate(length)) return false;
            for (var n = Math.Max(0, (int)length - 1); n <= (int)length + 1; n++)
                values.Add(new string('a', n));
            return true;
        }
    }

    // Equality of an entity can ignore fields. Reproduction needs every field, including decimal representation.
    internal static object Identity(object value) => value switch
    {
        decimal d => decimal.GetBits(d),
        RecordValue record => new object[] { record.TypeName, record.Fields.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new[] { p.Key, Identity(p.Value) }).ToArray() },
        VariantValue variant => new object[] { variant.Union, variant.Variant, (variant.Payload ?? []).Select(Identity).ToArray() },
        IReadOnlyList<object> list => list.Select(Identity).ToArray(),
        _ => value,
    };
}
