using System.Collections;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    // One axis may itself be a product. A truncated axis can supply examples but cannot certify exhaustion.
    private const int AxisLimit = RecordDrawBudget;

    private sealed record Axis(object[] Values, bool Finite, Func<object, bool> Fits, Func<Random, object>? Draw = null);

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
        var count = (int)Math.Min(AxisLimit, size ?? AxisLimit);
        return new Axis([.. Enumerable.Range(0, count).Select(i => make(TupleAt(values, i)))],
            size is <= AxisLimit && axes.All(a => a.Finite), fits);
    }

    private static Axis? Domain(BoundType type, BoundModule hir, int depth, EquivalenceSeeds seeds)
    {
        var analysis = hir.Analysis;
        if (depth > MaxRecordDepth || analysis.ResolveBaseType(type) is not { } resolved) return null;
        var basis = resolved.Base;
        if (basis.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" })
            return new Axis([false, true], true, value => value is bool);
        if (basis.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && basis.TypeArguments.Count == 1)
        {
            if (Domain(basis.TypeArguments[0], hir, depth + 1, seeds) is not { } element) return null;
            var lists = new List<object> { Array.Empty<object>() };
            foreach (var item in element.Values.Take(AxisLimit / MaxDrawnListLength))
                for (var length = 1; length <= MaxDrawnListLength; length++)
                    lists.Add(Enumerable.Repeat(item, length).ToArray());
            return new Axis([.. lists], false, value => value is IList and IReadOnlyList<object> list
                && list.Count <= MaxDrawnListLength && list.All(element.Fits));
        }
        if (basis.Identity is BoundTypeIdentity.BuiltIn builtin)
        {
            if (GenFor(type, hir, depth, seeds).Gen is ScalarGen scalar)
                return new Axis([.. scalar.Boundaries], false, value => builtin.Name switch
                {
                    "Integer" => value is BigInteger n && n >= long.MinValue && n <= long.MaxValue,
                    "Decimal" => value is decimal,
                    "Rational" => value is Rational,
                    _ => false,
                }, Generators[scalar.BaseType].Random);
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
                foreach (var field in record.Fields)
                {
                    if (analysis.MemberTypeOf(basis, field.Name) is not { } fieldType
                        || Domain(fieldType, hir, depth + 1, seeds) is not { } axis) return null;
                    fields.Add(axis);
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
                            || Domain(fieldType, owner, depth + 1, seeds) is not { } axis) return null;
                        fields.Add(axis);
                    }
                    cases.Add(variant.Name, Product([.. fields],
                        tuple => new VariantValue(union.Name, variant.Name, tuple.Length == 0 ? null : tuple),
                        value => value is VariantValue v && (v.Payload?.Count ?? 0) == fields.Count
                            && fields.Select((f, i) => f.Fits(v.Payload![i])).All(ok => ok)));
                }
                return new Axis([.. cases.Values.SelectMany(c => c.Values)], cases.Values.All(c => c.Finite),
                    value => value is VariantValue v && v.Union == union.Name
                        && cases.TryGetValue(v.Variant, out var axis) && axis.Fits(value));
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
    private static object Identity(object value) => value switch
    {
        decimal d => decimal.GetBits(d),
        RecordValue record => new object[] { record.TypeName, record.Fields.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new[] { p.Key, Identity(p.Value) }).ToArray() },
        VariantValue variant => new object[] { variant.Union, variant.Variant, (variant.Payload ?? []).Select(Identity).ToArray() },
        IReadOnlyList<object> list => list.Select(Identity).ToArray(),
        _ => value,
    };
}
