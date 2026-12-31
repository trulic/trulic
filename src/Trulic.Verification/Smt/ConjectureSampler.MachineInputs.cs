using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    /// <summary>A place where a value enters a machine: a command parameter, a fact field, a field of a start record or a
    /// capability, which has no type.</summary>
    internal sealed class InputPlace(string name, BoundType? type, BoundModule module)
    {
        private object? _example;

        internal string Name => name;

        /// <summary>A value that passes the checks of the type, or null when the sampler finds none.</summary>
        internal object? Example => _example ??= type is null ? DefaultOf(new(name, null, Capability: true)) : Values?.Values.FirstOrDefault();

        /// <summary>Every value of the place, before its checks apply, or null when there are more than
        /// <paramref name="limit"/>.</summary>
        internal object[]? All(int limit) => type is not null && Values?.All is { } all && all.Size <= limit
            ? [.. Enumerable.Range(0, (int)all.Size).Select(i => all.At(i))] : null;

        private Axis? Values => Domain(type!, module, 0, EquivalenceSeeds.None, "", null);
    }

    /// <summary>
    /// The inputs of one machine for a search that visits every state. It lists each Boolean, enum member, union case and
    /// option case. An <see cref="OpaqueValue"/> stands for all values of every other place until a rule reads one of them.
    /// Then <see cref="TryList"/> lists the place, when its type is finite.
    /// </summary>
    internal sealed class MachineInputs(BoundModule module, CoreEvaluator evaluator, CoreProgramModule core, CoreNode at, int limit)
    {
        // The name alone is not enough: two fact unions can declare one case, and an option and its value share a name.
        private readonly record struct Site(int Root, string Name, int Depth)
        {
            internal Site Part(string? part) => new(Root, Join(Name, part), Depth + 1);
        }

        private readonly Dictionary<Site, InputPlace> _places = [];
        private readonly HashSet<InputPlace> _listed = [];

        /// <summary>Why these inputs do not cover the machine, or null when they do.</summary>
        internal string? Problem { get; private set; }

        internal bool TryList(InputPlace place) => place.All(limit) is not null && _listed.Add(place);

        internal OpaqueValue Capability(string name) => new(Place(new(-2, name, 0), null));

        /// <summary>The values of one input. <paramref name="root"/> tells the command or fact that takes it from the others.</summary>
        internal object[] Of(BoundType type, int root, string name) => Values(type, new(root, name, 0));

        /// <summary>The records of <paramref name="type"/> whose <paramref name="field"/> holds the case
        /// <paramref name="state"/>, before the checks of the record apply.</summary>
        internal object[] Records(BoundType type, BoundRecordDecl owner, string field, string state) =>
            Record(type, owner, new(-1, owner.Name, 0), (name, values) =>
                name == field ? [.. values.Where(value => value is VariantValue variant && variant.Variant == state)] : values);

        /// <summary><paramref name="value"/> with a concrete value in each place that <paramref name="known"/> admits.</summary>
        internal static object Concrete(object value, Func<InputPlace, bool>? known = null)
        {
            object Part(object part) => Concrete(part, known);
            return value switch
            {
                OpaqueValue { Source: InputPlace place } => known?.Invoke(place) == false ? value : place.Example!,
                VariantValue { Payload: { } payload } variant => variant with { Payload = [.. payload.Select(Part)] },
                RecordValue record => record with { Fields = record.Fields.ToDictionary(f => f.Key, f => Part(f.Value), StringComparer.Ordinal) },
                Option<object?> { IsSome: true } option => Option.Some<object?>(Part(option.Value!)),
                MapValue map => new MapValue([.. map.Entries.Select(e => KeyValuePair.Create(Part(e.Key), (object?)Part(e.Value!)))]),
                IReadOnlyList<object> list => list.Select(Part).ToList(),
                _ => value,
            };
        }

        private InputPlace Place(Site site, BoundType? type)
        {
            if (_places.TryGetValue(site, out var known)) return known;
            var place = _places[site] = new(site.Name, type, module);
            if (place.Example is null) Problem ??= $"Trulic found no value for `{site.Name}`";
            return place;
        }

        private object[] Values(BoundType type, Site site)
        {
            if (Parts(type, site) is not { } parts) return Whole(type, site);
            return !HasChecks(type, module) ? parts
                // A check that reads a part limits the parts together, so one value stands for the whole.
                : Admitted(type, parts) ?? Whole(type, site);
        }

        private object[] Whole(BoundType type, Site site)
        {
            var place = Place(site, type);
            if (!_listed.Contains(place)) return [new OpaqueValue(place)];
            if (Admitted(type, place.All(limit)!) is { } values) return values;
            Problem ??= $"Trulic could not check the values of `{site.Name}`";
            return [];
        }

        // Null when a check reads an opaque part or gives no answer.
        private object[]? Admitted(BoundType type, object[] values)
        {
            try
            {
                return [.. values.Where(value =>
                {
                    evaluator.BeginRun();
                    return SampleValues.TryToEvaluator(evaluator, value, type, core, at, out _);
                })];
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
        }

        private object[]? Parts(BoundType type, Site site)
        {
            var analysis = module.Analysis;
            if (analysis.ResolveBaseType(type) is not { Base: var basis }) return null;
            switch (basis)
            {
                case { Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" } }:
                    return [false, true];
                case { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var held] } when site.Depth < MaxRecordDepth:
                    return [Option.None<object?>(), .. Values(held, site.Part(null)).Select(value => (object)Option.Some<object?>(value))];
                case { Identity: BoundTypeIdentity.BuiltIn }:
                    return null;
            }
            if (site.Depth > MaxRecordDepth || analysis.ResolvedDeclarationOf(basis) is not { } found) return null;
            switch (module.Declaring(found.Module).Node(found.Declaration))
            {
                case BoundRecordDecl record:
                    return Record(basis, record, site, (_, values) => values);
                case BoundEnumDecl enumeration:
                    return [.. enumeration.Members.Select(member => new VariantValue(enumeration.Name, member.Name))];
                case BoundUnionDecl or BoundErrorDecl when analysis.DeclarationOf(basis) is { } declaration:
                    return [.. CheckCarriers.CasesOf(basis, declaration, analysis).SelectMany(@case => Product(
                        [.. @case.Payload.Select((field, i) => Values(field.Type, site.Part(Join(@case.Name, field.Member))))], site.Name)
                        .Select(payload => (object)new VariantValue(declaration.Name, @case.Name, payload.Length == 0 ? null : payload)))];
                default:
                    return null;
            }
        }

        private object[] Record(BoundType type, BoundRecordDecl record, Site site, Func<string, object[], object[]> select)
        {
            var names = record.Fields.Select(field => field.Name).ToArray();
            var fields = new object[names.Length][];
            for (var i = 0; i < names.Length; i++)
            {
                if (module.Analysis.MemberTypeOf(type, names[i]) is not { } held)
                {
                    Problem ??= $"`{Join(site.Name, names[i])}` has no known type";
                    return [];
                }
                fields[i] = select(names[i], Values(held, site.Part(names[i])));
            }
            var equality = EqualityFieldsOf(record);
            return [.. Product(fields, site.Name).Select(values => (object)new RecordValue(record.Name,
                names.Zip(values).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal), equality))];
        }

        /// <summary>Each combination of one value from each axis.</summary>
        internal IEnumerable<object[]> Product(object[][] axes, string name)
        {
            List<object[]> listed = [.. axes];
            if (Population(listed) is not { } size || size > limit)
            {
                Problem ??= $"`{name}` has more than {limit.ToString("N0", CultureInfo.InvariantCulture)} combinations of values";
                yield break;
            }
            for (var i = 0; i < size; i++)
            {
                var tuple = new object[axes.Length];
                FillTuple(listed, i, tuple);
                yield return tuple;
            }
        }

        internal static string Join(string path, string? part) => path.Length == 0 ? part ?? "" : part is null ? path : path + "." + part;
    }
}
