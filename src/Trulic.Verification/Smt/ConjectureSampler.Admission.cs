using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
public sealed partial class ConjectureSampler
{
    private const int AdmissionTries = 16;
    private const int AdmissionProbes = 256;

    // No host can supply a value that breaks the checks of its own type, so a draw of one would only spend the budget. A
    // listing keeps each value. The search counts what the checks exclude.
    private static Axis Admitted(Axis axis, BoundType type, BoundModule hir, EquivalenceSeeds seeds)
    {
        if (axis.Admits is not null || axis.Values.Length == 0 || !HasChecks(type, hir) || Admission.Of(type, hir) is not { } admission) return axis;
        var basis = hir.Analysis.BaseTypeName(type) ?? "";
        var values = axis.Values.Where(admission.Admits).ToArray();
        if (values.Length == 0) values = Found(TypeRows(type, hir, seeds).SelectMany(rows => Written(rows, basis, hir)).Concat(seeds.RowValues ?? []));
        if (values.Length == 0 && axis.All is { Size: <= AxisLimit } all)
        {
            values = Found(Enumerable.Range(0, (int)all.Size).Select(i => all.At(i)));
            // The checks reject every value. The listing shows it.
            if (values.Length == 0) return axis;
        }
        if (values.Length == 0 && axis.Draw is { } probe)
        {
            var random = new Random(0);
            values = Found(Enumerable.Range(0, AdmissionProbes).Select(_ => probe(random, false)));
        }
        if (values.Length == 0)
            return HostScalar.Named(basis) is not null || ConversionLattice.IsNumeric(basis)
                ? axis with { Values = [], Draw = null, Admits = admission.Admits } : axis;
        return axis with
        {
            Values = values,
            Admits = admission.Admits,
            Draw = axis.Draw is not { } draw ? null : (random, retry) =>
            {
                for (var tries = 0; tries < AdmissionTries; tries++)
                    if (draw(random, retry && tries % 2 == 0) is var drawn && admission.Admits(drawn)) return drawn;
                return values[random.Next(values.Length)];
            },
        };

        object[] Found(IEnumerable<object> candidates) =>
            [.. candidates.Where(value => axis.Fits(value) && admission.Admits(value)).Distinct().Take(TextValueLimit)];
    }

    private static IEnumerable<BoundVerify> TypeRows(BoundType type, BoundModule hir, EquivalenceSeeds seeds) =>
        seeds.RowValues is null ? [] : AliasesOf(type, hir).SelectMany(alias => alias.Verify);

    private static bool HasChecks(BoundType type, BoundModule hir) =>
        AliasesOf(type, hir).Any(alias => !alias.Checks.IsEmpty)
        || hir.Analysis.ResolveBaseType(type) is { } resolved && hir.Analysis.ResolvedDeclarationOf(resolved.Base) is { } found
            && hir.Declaring(found.Module).Node(found.Declaration) is BoundRecordDecl { Checks.IsEmpty: false };

    private static IEnumerable<BoundTypeAliasDecl> AliasesOf(BoundType type, BoundModule hir) =>
        (hir.Analysis.ResolveBaseType(type)?.AliasPath ?? [])
            .Select(hop => hir.Analysis.DeclarationOf(hop) is { } found ? hir.Declaring(found.Module).Node(found.Declaration) : null)
            .OfType<BoundTypeAliasDecl>();

    // The author's examples and rows satisfy checks that relate several fields, which independent draws seldom do.
    private static Axis WithExamples(Axis axis, BoundRecordDecl record, BoundType type, BoundModule hir, Axis[] fields, IReadOnlyList<object> rows)
    {
        if (axis.All is { Size: <= AxisLimit } || record.Examples.IsEmpty && record.Checks.IsEmpty || Admission.Of(type, hir) is not { } admission) return axis;
        var written = record.Examples.Select(example => admission.Example(example.Name)).OfType<RecordValue>();
        RecordValue[] examples = [.. written.Concat(record.Checks.IsEmpty ? [] : rows.OfType<RecordValue>()).Where(value => axis.Fits(value)).Take(TextValueLimit)];
        if (examples.Length == 0) return axis;
        var open = Enumerable.Range(0, fields.Length).Where(i => fields[i].Values.Length > 0).ToArray();
        return axis with
        {
            Values = [.. axis.Values.Take(1), .. examples, .. axis.Values.Skip(1)],
            Draw = (random, retry) =>
            {
                if (axis.Draw is { } independent && random.Next(2) == 0) return independent(random, retry);
                var example = examples[random.Next(examples.Length)];
                if (open.Length == 0) return example;
                var changed = new Dictionary<string, object>(example.Fields, StringComparer.Ordinal);
                for (var left = random.Next(1, 3); left > 0; left--)
                {
                    var i = open[random.Next(open.Length)];
                    changed[record.Fields[i].Name] = fields[i].Pick(random, retry);
                }
                return new RecordValue(example.TypeName, changed, example.EqualityFields);
            },
        };
    }

    /// <summary>The value and each value that it holds.</summary>
    private static IEnumerable<object> ValuesIn(object value) => (value switch
    {
        RecordValue record => record.Fields.Values,
        VariantValue variant => variant.Payload ?? [],
        Option<object?> { IsSome: true, Value: { } held } => [held],
        MapValue map => map.Entries.SelectMany(entry => new[] { entry.Key, entry.Value! }),
        IReadOnlyList<object> list => list,
        _ => [],
    }).SelectMany(ValuesIn).Prepend(value);

    // An axis can outlive its search and serve another thread. The evaluator runs one value at a time.
    private sealed class Admission(SampleRun run, BoundType type, CoreProgramModule module, CoreNode at)
    {
        private static readonly ConditionalWeakTable<BoundModule, ConcurrentDictionary<string, Admission?>> Cache = new();
        private readonly Lock _gate = new();

        internal static Admission? Of(BoundType type, BoundModule hir)
        {
            var perModule = Cache.GetOrCreateValue(hir);
            var key = TypeIdentityKey(type);
            if (perModule.TryGetValue(key, out var cached))
                return cached;
            var program = SampleProgram.For(hir);
            var built = program.Program.Module(hir.Name) is { } module && module.Core.Declarations.FirstOrDefault() is { } at
                ? new Admission(new SampleRun(program, ""), type, module, at) : null;
            perModule.TryAdd(key, built);
            return built;
        }

        /// <summary>Whether the checks accept the value. A check that fails to run accepts it, so the search reports the
        /// defect or the gap.</summary>
        internal bool Admits(object value)
        {
            try { return Run(() => SampleValues.TryToEvaluator(run.Evaluator, value, type, module, at, out _)); }
            catch (Exception ex) when (CoreEvaluationRefusal.Within(ex) is not null) { return true; }
            catch (Exception ex) when (OutsideDomain(run, ex)) { return run.LandingOf(ex) is null && DefectOf(ex) is not null; }
        }

        /// <summary>The value of an example of the type, or null when the evaluator cannot read it.</summary>
        internal object? Example(string name)
        {
            try { return Run(() => SampleValues.FromEvaluator(run.Evaluator.Example(type, name, module, at), run.Program.Program)); }
            catch (Exception refused) when (refused is CoreEvaluationRefusal || OutsideDomain(run, refused)) { return null; }
        }

        private T Run<T>(Func<T> body)
        {
            lock (_gate)
            {
                run.ResetForNextObservation();
                return run.Run(body);
            }
        }
    }
}
