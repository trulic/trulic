using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    private const int AxisLimit = RecordDrawBudget;

    /// <summary>Every value of a finite type by position, before its checks apply.</summary>
    private sealed record Every(long Size, Func<long, object> At)
    {
        internal static Every Of(object[] values) => new(values.Length, i => values[i]);
    }

    // The values are where a search starts. Without one, the search can only list a finite type. Only such a type can certify
    // exhaustion.
    private sealed record Axis(object[] Values, Every? All, Func<object, bool> Fits, Func<Random, bool, object>? Draw = null)
    {
        /// <summary>Whether a value passes the checks of its type, or null when no such check exists.</summary>
        internal Func<object, bool>? Admits { get; init; }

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
        /// <summary>The most inputs that a search can use, or zero when it cannot build one.</summary>
        internal int Capacity { get; }
        /// <summary>Whether each type has a value without the examples. The guided search can still start from them.</summary>
        internal bool CanDraw => _axes.Length > 0 && _axes.All(axis => axis.Values.Length > 0);
        internal object[] Draw(Random random, bool retry) => DrawTuple(_axes, random, retry);

        internal static IndependentInputs For(BoundFunctionDecl function, BoundModule module, BoundForall? claim, int assertion)
        {
            if (!Supported(function, module) || claim?.Bindings.Any(b => b.UsedAtTwoTypes) == true
                || HostInAssertion(module, claim, assertion) is not null) return Unavailable;
            var inputs = InputsOf(function, claim);
            var axes = new Axis[inputs.Length];
            for (var i = 0; i < inputs.Length; i++)
            {
                if (DomainOf(inputs[i], module, EquivalenceSeeds.None, null) is not { } axis) return Unavailable;
                axes[i] = axis;
            }
            return new(axes, (int)Math.Min(int.MaxValue, Population(axes) ?? int.MaxValue));
        }
    }

    private static long? Population(List<object[]> axes)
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

    private static long? Population(Axis[] axes)
    {
        long count = 1;
        foreach (var axis in axes)
        {
            if (axis.All is not { } all || count > long.MaxValue / Math.Max(1, all.Size)) return null;
            count *= all.Size;
        }
        return count;
    }

    private static object[] TupleAt(Axis[] axes, long index)
    {
        var tuple = new object[axes.Length];
        for (var i = 0; i < axes.Length; i++)
        {
            tuple[i] = axes[i].All!.At(index % axes[i].All!.Size);
            index /= axes[i].All!.Size;
        }
        return tuple;
    }

    private static void FillTuple(List<object[]> axes, long index, object[] tuple)
    {
        for (var i = 0; i < axes.Count; i++)
        {
            tuple[i] = axes[i][index % axes[i].Length];
            index /= axes[i].Length;
        }
    }

    private static Axis Product(Axis[] axes, Func<object[], object> make, Func<object, bool> fits)
    {
        var size = Population(axes);
        var known = axes.All(axis => axis.Values.Length > 0);
        var tuples = !known ? [] : size is <= AxisLimit ? Enumerable.Range(0, (int)size).Select(i => TupleAt(axes, i))
            : Neighbours([.. axes.Select(axis => axis.Values)]).Take(AxisLimit);
        return new Axis([.. tuples.Select(make)], size is { } all ? new(all, i => make(TupleAt(axes, i))) : null, fits,
            known ? (random, retry) => make(DrawTuple(axes, random, retry)) : null);
    }

    // Most amounts, rates and quantities are whole or have two decimals, and lie well inside this range.
    private const long EverydayLimit = 1_000_000;

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Func<Random, bool, object> NumberDraws(string type, IReadOnlyList<BoundCheck> checks, TargetSet? targets,
        string slot, BoundModule hir)
    {
        var whole = type == "Integer";
        // The limits suggest useful intervals. Only the checks and filter can admit an input.
        var points = new SortedSet<Rational>();
        foreach (var check in checks)
            foreach (var expression in HirWalk.DescendantsAndSelf(check.Condition).OfType<BoundExpr>())
                if (expression is BoundLiteral or BoundUnary or BoundConstReference) Add(expression);
        if (targets?.Filter is { } filter)
            foreach (var test in HirWalk.DescendantsAndSelf(filter).OfType<BoundBinary>())
                if (ComparedWith(test, slot) is { } pair) Add(pair.Bound);
        if (points.Count < 2)
        {
            if (whole) return Any;
            points.UnionWith([new Rational(-EverydayLimit), new Rational(EverydayLimit)]);
        }
        var limits = points.ToArray();
        return (random, retry) =>
        {
            if (retry || random.Next(4) == 0) return Any(random, retry);
            var i = random.Next(limits.Length - 1);
            if (whole) return new BigInteger(random.NextInt64((long)limits[i].Numerator, (long)limits[i + 1].Numerator));
            var scale = random.Next(3) switch { 0 => 1, 1 => 10, _ => 100 };
            var units = random.NextInt64(Units(limits[i], scale), Units(limits[i + 1], scale) + 1);
            return type == "Decimal" ? (object)((decimal)units / scale) : new Rational(units, scale);
        };

        static long Units(Rational limit, int scale)
        {
            var units = BigInteger.DivRem(limit.Numerator * scale, limit.Denominator, out var rest);
            return (long)(rest.Sign < 0 ? units - 1 : units);
        }

        object Any(Random random, bool retry) => !whole || !retry && random.Next(2) == 0
            ? Generators[type].Random(random) : new BigInteger(random.NextInt64(long.MinValue, long.MaxValue));

        void Add(BoundExpr bound)
        {
            var value = Threshold(bound, hir, targets);
            if (value is null || !IsExactNumber(value)) return;
            var number = ToRational(value);
            if (whole ? number.Denominator.IsOne && number >= long.MinValue && number <= long.MaxValue
                : number >= -long.MaxValue / 1000 && number <= long.MaxValue / 1000) points.Add(number);
        }
    }

    /// <summary>A check of the record at <paramref name="Owner"/>, which can limit a field below it.</summary>
    private readonly record struct FieldCheck(string Owner, BoundCheck Check);

    // The whole numbers that the checks leave, when they state both limits. Each condition of a conjunction must hold.
    private static (long Least, long Most)? RangeOf(string slot, IReadOnlyList<BoundCheck> own, IReadOnlyList<FieldCheck> outer, BoundModule hir)
    {
        BigInteger? least = null, most = null;
        foreach (var check in own) Narrow(check.Condition, "value");
        foreach (var (owner, check) in outer)
            if (slot.StartsWith(owner + ".", StringComparison.Ordinal)) Narrow(check.Condition, slot[(owner.Length + 1)..]);
        return least is { } from && most is { } to && from >= long.MinValue && to <= long.MaxValue
            && from <= to && to - from < long.MaxValue ? ((long)from, (long)to) : null;

        void Narrow(BoundExpr condition, string subject)
        {
            if (HirBinder.Unwrap(condition) is not BoundBinary test) return;
            if (test.Operator == "&&")
            {
                Narrow(test.Left, subject);
                Narrow(test.Right, subject);
                return;
            }
            var reverse = SubjectOf(test.Right) == subject;
            if (!reverse && SubjectOf(test.Left) != subject) return;
            if (Threshold(HirBinder.Unwrap(reverse ? test.Left : test.Right), hir, null) is not { } bound
                || !IsExactNumber(bound) || ToRational(bound) is not { Denominator.IsOne: true, Numerator: var n }) return;
            switch (test.Operator, reverse)
            {
                case (">=", false) or ("<=", true): least = least is { } a ? BigInteger.Max(a, n) : n; break;
                case (">", false) or ("<", true): least = least is { } b ? BigInteger.Max(b, n + 1) : n + 1; break;
                case ("<=", false) or (">=", true): most = most is { } c ? BigInteger.Min(c, n) : n; break;
                case ("<", false) or (">", true): most = most is { } d ? BigInteger.Min(d, n - 1) : n - 1; break;
            }
        }

        static string? SubjectOf(BoundExpr expression) => HirBinder.Unwrap(expression) switch
        {
            BoundPath { Head: BoundFieldSymbol } path => string.Join(".", path.Parts),
            BoundMemberAccess member when SubjectOf(member.Object) is { } owner => owner + "." + member.Member,
            BoundReference { Symbol: BoundFieldSymbol or BoundParameterSymbol } reference => reference.Name,
            _ => null,
        };
    }

    private static readonly ConditionalWeakTable<BoundModule, ConcurrentDictionary<(string TypeKey, int Depth), Axis?>> IndependentTypeDomainCache = new();

    private static string TypeIdentityKey(BoundType type)
    {
        if (type.TypeArguments.Count == 0)
            return IdentityTag(type.Identity);
        var sb = new StringBuilder(64);
        AppendTypeIdentityKey(sb, type);
        return sb.ToString();

        static string IdentityTag(BoundTypeIdentity id) => id switch
        {
            BoundTypeIdentity.BuiltIn b => "B:" + b.Name,
            BoundTypeIdentity.Declared d => "D:" + d.ModuleName + "." + d.Name,
            BoundTypeIdentity.TypeParameter tp => "P:" + tp.ModuleName + "." + tp.DeclarationName + "." + tp.Name,
            BoundTypeIdentity.Case c => "C:" + c.ModuleName + "." + c.UnionName + "." + c.CaseName,
            _ => id.ToString(),
        };

        static void AppendTypeIdentityKey(StringBuilder sb, BoundType t)
        {
            sb.Append(IdentityTag(t.Identity));
            if (t.TypeArguments.Count == 0) return;
            sb.Append('<');
            for (var i = 0; i < t.TypeArguments.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendTypeIdentityKey(sb, t.TypeArguments[i]);
            }
            sb.Append('>');
        }
    }

    private static Axis? Domain(BoundType type, BoundModule hir, int depth, EquivalenceSeeds seeds,
        string slot, TargetSet? targets, IReadOnlyList<FieldCheck>? checks = null)
    {
        if (ReferenceEquals(seeds, EquivalenceSeeds.None) && targets is null && (checks is null || checks.Count == 0))
        {
            var perModule = IndependentTypeDomainCache.GetOrCreateValue(hir);
            var key = (TypeIdentityKey(type), depth);
            if (perModule.TryGetValue(key, out var cached))
                return cached;
            var built = AnyValue(type, hir, depth, seeds, slot, targets, checks) is { } axis ? Admitted(axis, type, hir, seeds) : null;
            perModule.TryAdd(key, built);
            return built;
        }
        return AnyValue(type, hir, depth, seeds, slot, targets, checks) is { } a ? Admitted(a, type, hir, seeds) : null;
    }

    // The values of a built-in scalar that a check or a row writes, each with the values next to it.
    private static IEnumerable<object> Written(BoundNode root, string type, BoundModule hir)
    {
        var scalar = HostScalar.Named(type);
        foreach (var expression in HirWalk.DescendantsAndSelf(root).OfType<BoundExpr>())
        {
            if (expression is not (BoundLiteral or BoundUnary or BoundConstReference)) continue;
            // The type of a text tells whether the rule reads it as this scalar.
            var value = scalar is null || expression is not BoundLiteral { Kind: LiteralKind.String, Type: var typed } text
                ? Threshold(expression, hir, null)
                : typed is not null && hir.Analysis.BaseTypeName(typed) == type ? scalar.TryRead(text.Value) : null;
            if (value is null) continue;
            if (scalar is not null)
            {
                if (!scalar.Holds(value)) continue;
                yield return value;
                foreach (var near in scalar.Near(value)) yield return near;
            }
            else if (IsExactNumber(value) && ConversionLattice.IsNumeric(type))
                foreach (var step in new[] { 0, -1, 1 })
                    if (NumberOf(type, ToRational(value) + step) is { } near) yield return near;
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Axis? AnyValue(BoundType type, BoundModule hir, int depth, EquivalenceSeeds seeds,
        string slot, TargetSet? targets, IReadOnlyList<FieldCheck>? checks)
    {
        var analysis = hir.Analysis;
        if (analysis.ResolveBaseType(type) is not { } resolved) return null;
        var basis = resolved.Base;
        // A recursive type needs an end. At the depth limit the search draws an empty container, or a case that it can still
        // build. An example can nest deeper, so the limit does not narrow what fits.
        var last = depth >= MaxRecordDepth;
        Axis? Held(BoundType held) => depth > MaxRecordDepth ? null : Domain(held, hir, depth + 1, seeds, slot, null);
        switch (basis)
        {
            case { Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" } }:
                return new Axis([false, true], Every.Of([false, true]), value => value is bool);
            case { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var item] }:
                return Held(item) is { } element ? ListDomain(element)
                    : last ? new Axis([Array.Empty<object>()], null, value => value is IReadOnlyList<object>) : null;
            case { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var held] }:
                return Held(held) is { } some ? OptionDomain(some)
                    : last ? new Axis([Option.None<object?>()], null, value => value is Option<object?>) : null;
            case { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var entry] }:
                return Held(key) is { } keys && Held(entry) is { } entries
                    ? MapDomain(keys, entries) : last ? new Axis([new MapValue([])], null, value => value is MapValue) : null;
        }
        if (basis.Identity is BoundTypeIdentity.BuiltIn builtin)
        {
            if (GenFor(type, hir, depth: 0, seeds).Gen is ScalarGen scalar)
            {
                IReadOnlyList<BoundCheck> constraints = checks is { Count: > 0 }
                    ? [.. scalar.AliasChecks, .. checks.Select(check => check.Check)] : scalar.AliasChecks;
                var boundaries = (checks is { Count: > 0 } ? EquivalenceBoundaries(scalar.BaseType, constraints, seeds) : scalar.Boundaries)
                    .Concat(constraints.SelectMany(check => Written(check.Condition, scalar.BaseType, hir))).Distinct();
                var draws = NumberDraws(scalar.BaseType, constraints, targets, slot, hir);
                if (builtin.Name == "Integer" && RangeOf(slot, scalar.AliasChecks, checks ?? [], hir) is var (least, most))
                {
                    bool Within(object value) => value is BigInteger n && n >= least && n <= most;
                    var all = new Every(most - least + 1, i => new BigInteger(least + i));
                    return new Axis([.. boundaries.Where(Within).Concat([all.At(0), all.At(all.Size - 1)]).Distinct()], all, Within,
                        (random, retry) => draws(random, retry) is var drawn && Within(drawn) ? drawn : all.At(random.NextInt64(all.Size)));
                }
                return new Axis([.. boundaries], null, value => builtin.Name switch
                {
                    "Integer" => value is BigInteger n && n >= long.MinValue && n <= long.MaxValue,
                    "Decimal" => value is decimal,
                    "Rational" => value is Rational,
                    _ => false,
                }, draws);
            }
            if (builtin.Name == "String") return TextDomain(type, hir, seeds, checks);
            if (HostScalar.Named(builtin.Name) is not { } host) return null;
            var axis = HostDomain(host, seeds);
            return axis.All is not null ? axis : axis with
            {
                Values = [.. axis.Values.Concat(AliasesOf(type, hir).SelectMany(alias => alias.Checks)
                    .Concat((checks ?? []).Select(check => check.Check))
                    .SelectMany(check => Written(check.Condition, builtin.Name, hir))).Distinct().Take(AxisLimit)],
            };
        }
        if (depth > MaxRecordDepth || analysis.ResolvedDeclarationOf(basis) is not { } found) return null;
        var owner = hir.Declaring(found.Module);
        switch (owner.Node(found.Declaration))
        {
            case BoundRecordDecl record:
            {
                var fields = new List<Axis>();
                IReadOnlyList<FieldCheck> fieldChecks = [.. checks ?? [], .. record.Checks.Select(check => new FieldCheck(slot, check))];
                foreach (var field in record.Fields)
                {
                    var path = slot + "." + field.Name;
                    if (analysis.MemberTypeOf(basis, field.Name) is not { } fieldType
                        || Domain(fieldType, hir, depth + 1, seeds, path, targets, fieldChecks) is not { } axis) return null;
                    var ordered = Targets(path, fieldType, hir, targets, axis);
                    if (axis.All is not null) ordered = [.. ordered.Distinct()];
                    // A failure appears sooner when the listed values start at the ones that the rule compares.
                    fields.Add(axis with { Values = ordered, All = axis.All?.Size == ordered.Length ? Every.Of(ordered) : axis.All });
                }
                var names = record.Fields.Select(f => f.Name).ToArray();
                var equality = EqualityFieldsOf(record);
                var product = Product([.. fields], tuple => new RecordValue(record.Name,
                    names.Zip(tuple).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal), equality),
                    value => value is RecordValue r && r.TypeName == record.Name && r.Fields.Count == fields.Count
                        && names.Select((name, i) => r.Fields.TryGetValue(name, out var item) && fields[i].Fits(item)).All(ok => ok));
                return seeds.RowValues is { } rows ? WithExamples(product, record, basis, hir, [.. fields], rows) : product;
            }
            case BoundEnumDecl enumeration:
            {
                var values = enumeration.Members.Select(m => (object)new VariantValue(enumeration.Name, m.Name)).ToArray();
                return new Axis(values, Every.Of(values), values.Contains);
            }
            case BoundUnionDecl or BoundErrorDecl when analysis.DeclarationOf(basis) is { } declaration:
            {
                var cases = new Dictionary<string, Axis>(StringComparer.Ordinal);
                var deeper = new HashSet<string>(StringComparer.Ordinal);
                foreach (var @case in CheckCarriers.CasesOf(basis, declaration, analysis))
                {
                    var fields = @case.Payload.Select(field =>
                        Domain(field.Type, hir, depth + 1, seeds, field.Member ?? "", null)).ToArray();
                    if (fields.Contains(null))
                    {
                        if (!last) return null;
                        deeper.Add(@case.Name);
                        continue;
                    }
                    cases.Add(@case.Name, Product(fields!,
                        tuple => new VariantValue(declaration.Name, @case.Name, tuple.Length == 0 ? null : tuple),
                        value => value is VariantValue v && (v.Payload?.Count ?? 0) == fields.Length
                            && fields.Select((f, i) => f!.Fits(v.Payload![i])).All(ok => ok)));
                }
                if (cases.Count == 0) return null;
                var variants = cases.Values.ToArray();
                var known = variants.All(c => c.Values.Length > 0);
                return new Axis(known ? [.. variants.SelectMany(c => c.Values)] : [], deeper.Count == 0 ? EveryCase(variants) : null,
                    value => value is VariantValue v && v.Union == declaration.Name
                        && (cases.TryGetValue(v.Variant, out var axis) ? axis.Fits(value) : deeper.Contains(v.Variant)),
                    known ? (random, retry) => variants[random.Next(variants.Length)].Pick(random, retry) : null);
            }
            default:
                return null;
        }
    }

    private static Every? EveryCase(Axis[] cases)
    {
        long size = 0;
        foreach (var each in cases)
        {
            if (each.All is not { } all || size > long.MaxValue - all.Size) return null;
            size += all.Size;
        }
        return new(size, index =>
        {
            var i = 0;
            for (; index >= cases[i].All!.Size; i++) index -= cases[i].All!.Size;
            return cases[i].All!.At(index);
        });
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Axis ListDomain(Axis element)
    {
        bool Fits(object value) => value is IList and IReadOnlyList<object> list && list.All(element.Fits);
        if (element.Values.Length == 0) return new Axis([], null, Fits);
        var lists = new List<object> { Array.Empty<object>() };
        foreach (var item in element.Values.Take(AxisLimit / MaxDrawnListLength))
            for (var length = 1; length <= MaxDrawnListLength; length++)
                lists.Add(Enumerable.Repeat(item, length).ToArray());
        return new Axis([.. lists], null, Fits,
            (random, retry) => Enumerable.Range(0, random.Next(MaxDrawnListLength + 1)).Select(_ => element.Pick(random, retry)).ToArray());
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Axis OptionDomain(Axis held)
    {
        object none = Option.None<object?>();
        var known = held.Values.Length > 0;
        return new Axis(known ? [none, .. held.Values.Take(AxisLimit - 1).Select(value => (object)Option.Some<object?>(value))] : [],
            held.All is { Size: < long.MaxValue } all ? new(all.Size + 1, i => i == 0 ? none : Option.Some<object?>(all.At(i - 1))) : null,
            value => value is Option<object?> option && (option.IsNone || option.Value is { } some && held.Fits(some)),
            known ? (random, retry) => random.Next(4) == 0 ? none : Option.Some<object?>(held.Pick(random, retry)) : null);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static Axis MapDomain(Axis keys, Axis entries)
    {
        static MapValue Of(IEnumerable<KeyValuePair<object, object?>> pairs)
        {
            var unique = new List<KeyValuePair<object, object?>>();
            foreach (var pair in pairs)
                if (!unique.Any(known => ValueEquals(known.Key, pair.Key))) unique.Add(pair);
            return new MapValue(unique);
        }

        bool Fits(object value) => value is MapValue map
            && map.Entries.All(pair => keys.Fits(pair.Key) && pair.Value is { } held && entries.Fits(held));
        if (keys.Values.Length == 0 || entries.Values.Length == 0) return new Axis([], null, Fits);
        var first = entries.Values[0];
        var maps = new List<object> { new MapValue([]) };
        maps.AddRange(entries.Values.Take(AxisLimit / 4).Select(value => new MapValue([new(keys.Values[0], value)])));
        maps.AddRange(keys.Values.Skip(1).Take(AxisLimit / 4).Select(key => new MapValue([new(key, first)])));
        maps.Add(Of(keys.Values.Take(MaxDrawnListLength).Select(key => new KeyValuePair<object, object?>(key, first))));
        return new Axis([.. maps], null, Fits,
            (random, retry) => Of(Enumerable.Range(0, random.Next(MaxDrawnListLength + 1))
                .Select(_ => new KeyValuePair<object, object?>(keys.Pick(random, retry), entries.Pick(random, retry)))));
    }

    private static Axis HostDomain(HostScalar scalar, EquivalenceSeeds seeds) => new(
        scalar.Finite ? scalar.Values : [.. scalar.Values.Union(seeds.HostValues.Where(scalar.Holds))],
        scalar.Finite ? Every.Of(scalar.Values) : null, scalar.Holds, scalar.Draw is { } draw ? (random, _) => draw(random) : null);

    // A rule reads its capabilities as inputs. A host supplies a collation by name, so the search uses only the default one
    // and cannot claim that it tried them all.
    private static Axis? CapabilityDomain(string capability, EquivalenceSeeds seeds) => capability switch
    {
        "Moment" => HostDomain(HostScalar.Instant, seeds),
        "CauseId" => HostDomain(HostScalar.Uuid, seeds),
        "Collation" => new Axis([CanonicalCapabilityDefaults.Collation], null, value => value.Equals(CanonicalCapabilityDefaults.Collation)),
        _ => null,
    };

    /// <summary>One value that a search chooses: a parameter or a claim's binding with its type, or a capability, which
    /// has none.</summary>
    internal readonly record struct InputSlot(string Name, BoundType? Type, bool Capability = false);

    /// <summary>The inputs of <paramref name="claim"/>, or of <paramref name="function"/>: its parameters, then its
    /// capabilities. A claim's assertion supplies the capabilities itself.</summary>
    internal static InputSlot[] InputsOf(BoundFunctionDecl function, BoundForall? claim = null) => claim is not null
        ? [.. claim.Bindings.Select(b => new InputSlot(b.Name, b.Type))]
        : [.. function.Parameters.Select(p => new InputSlot(p.Name, p.Type.Type)),
            .. function.Capabilities.Select(name => new InputSlot(CoreInterpreter.CapabilityName(name), null, Capability: true))];

    /// <summary>The value a verify row gives to a capability it does not name.</summary>
    internal static object? DefaultOf(InputSlot slot) => slot.Capability ? CapabilityDomain(slot.Name, EquivalenceSeeds.None)?.Values[0] : null;

    /// <summary>The capabilities that <paramref name="tuple"/> holds after its parameters, or null when it holds none.</summary>
    internal static IReadOnlyDictionary<string, object?>? CapabilitiesOf(InputSlot[] inputs, object[]? tuple)
    {
        if (inputs.Length == 0 || tuple?.Length != inputs.Length || !inputs[^1].Capability) return null;
        var held = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = inputs.Length - 1; i >= 0 && inputs[i].Capability; i--) held[inputs[i].Name] = tuple[i];
        return held;
    }

    private static Axis? DomainOf(InputSlot slot, BoundModule hir, EquivalenceSeeds seeds, TargetSet? targets) =>
        slot.Capability ? CapabilityDomain(slot.Name, seeds)
            : slot.Type is { } type ? Domain(type, hir, 0, seeds, slot.Name, targets) : null;

    // Equality of an entity can ignore fields. Reproduction needs every field, including decimal representation.
    internal static object Identity(object value) => value switch
    {
        decimal d => decimal.GetBits(d),
        RecordValue record => new object[] { record.TypeName, record.Fields.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new[] { p.Key, Identity(p.Value) }).ToArray() },
        VariantValue variant => new object[] { variant.Union, variant.Variant, (variant.Payload ?? []).Select(Identity).ToArray() },
        Option<object?> option => option.IsSome ? new object[] { "Some", Identity(option.Value!) } : new object[] { "None" },
        MapValue map => map.Entries.Select(pair => new[] { Identity(pair.Key), Identity(pair.Value!) }).ToArray(),
        IReadOnlyList<object> list => list.Select(Identity).ToArray(),
        _ => value,
    };
}
