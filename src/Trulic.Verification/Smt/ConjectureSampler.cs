using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    public const int DefaultCaseCount = 200;

    public enum Outcome
    {
        Verified,   // No counter-example in any sample; reports evaluated case count and seed
        Failed,     // A sample produced a counter-example
        Unverified, // The Core-IR evaluator could not run a sample (a form it refuses)
        Refused,    // The sampler declined for the reason in `Decline`.
    }

    public enum Decline
    {
        ExternTarget,

        BodylessTarget,

        BindingDomain,

        NoSampleReached,

        AssertionUnreached,
    }

    public readonly record struct Result(
        Outcome Outcome,
        string Detail,
        ulong Seed,
        int CasesRun,
        Decline? Declined = null,
        IReadOnlyList<Coverage.OutcomeKey>? Taken = null,
        bool LandingThrew = false,
        VerificationFailureReason? Reason = null,
        ThrownValidation? ThrownValidation = null,
        DefectKind? Defect = null,
        bool InFilter = false)
    {
        internal SampleMeasurement? Measurement { get; init; }
        internal IReadOnlyList<int>? AcceptedPerAssertion { get; init; }
    }

    internal static Result Sample(
        BoundForall conjecture,
        BoundFunctionDecl enclosingFunction,
        BoundModule hir,
        ulong seed,
        int caseCount = DefaultCaseCount, bool reuse = true, bool creditOutcomes = true)
    {
        ArgumentNullException.ThrowIfNull(conjecture);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(hir);

        return RunGuarded(seed, () => SampleCore(conjecture, enclosingFunction, hir, seed, caseCount, reuse, creditOutcomes));
    }

    // Review the same cases across equivalent rewrites and titles. The verification run keeps its own seed and coverage.
    internal static SampleMeasurement ReviewSample(BoundForall claim, BoundFunctionDecl subject, BoundModule module,
        SampleMeasurement measurement)
    {
        var seed = LogicHasher.HirNodeHash(claim with { Name = "" });
        var comparison = RunGuarded(seed, () => SampleCore(claim, subject, module, seed, DefaultCaseCount,
            reuse: true, creditOutcomes: false, observe: true));
        return comparison.Outcome switch
        {
            Outcome.Verified => measurement with { Observations = comparison.Measurement?.Observations },
            Outcome.Failed => measurement with { ReviewCounterexample = comparison.Detail },
            _ => measurement,
        };
    }

    internal static Result RunGuarded(ulong seed, Func<Result> core)
    {
        ArgumentNullException.ThrowIfNull(core);
        try
        {
            return core();
        }
        catch (Exception escaped)
        {
            return new Result(Outcome.Unverified,
                "the sampler could not prepare the claim, and drew no sample: "
                + CoreEvaluationRefusal.Told(escaped),
                seed, 0, Reason: OperationalReason(escaped));
        }
    }

    internal const string ExclusionMarker = "sample(s) left out";

    private static string Excluded(int count, int recordExhausted = 0) =>
        (count == 0
            ? ""
            : $"; {count} {ExclusionMarker} — a binding check could not be evaluated on them")
        + (recordExhausted == 0
            ? ""
            : $"; {recordExhausted} {ExclusionMarker} — no input drawn within the budget passed its checks");

    private static int BoundaryPhaseLength(int radix, int crossedBindings)
    {
        if (radix <= 0 || crossedBindings <= 0) return 0;
        var crossed = Math.Min(crossedBindings, MaxCrossedBindings);
        var sweeps = Pow(radix, crossed - 1);
        if (sweeps >= int.MaxValue / radix) return int.MaxValue;
        return 1 + radix * sweeps;
    }

    internal const string TruncationMarker = "boundary sweep did not finish";

    private static string Truncated(int phaseCases, int caseCount) =>
        phaseCases <= caseCount
            ? ""
            : $"; {TruncationMarker} — the phase is {phaseCases} case(s) and this run reached "
              + $"{caseCount}, so some boundary tuples were never drawn";

    internal static DefectKind? DefectOf(Exception escaped) => RuntimeDefects.KindOf(escaped);

    internal static Result EscapedSample(
        Exception escaped,
        ulong seed,
        int casesRun,
        bool counted,
        string site,
        string witness = "")
    {
        ArgumentNullException.ThrowIfNull(escaped);
        return DefectOf(escaped) is { } kind
            ? new Result(Outcome.Failed,
                $"defect ({kind.Label()}) {site}: {RuntimeDefects.Text(escaped, kind)}{witness}",
                seed, counted ? casesRun : casesRun + 1, Defect: kind)
            : new Result(Outcome.Unverified,
                $"interpreter could not evaluate {site}: "
                + $"{CoreEvaluationRefusal.Told(escaped)}{witness}",
                seed, casesRun, Reason: OperationalReason(escaped));
    }

    internal static VerificationFailureReason? OperationalReason(Exception exception) =>
        exception is EncoderResourceException || Trulic.Runtime.Internal.Verification.VerificationContext.IsOperationalFailure(exception)
            ? VerificationFailureReason.OperationalResourceFailure : null;

    private static Result SampleCore(
        BoundForall conjecture,
        BoundFunctionDecl enclosingFunction,
        BoundModule hir,
        ulong seed,
        int caseCount, bool reuse, bool creditOutcomes, bool observe = false)
    {
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
        {
            return new Result(Outcome.Refused,
                $"a forall claim on extern `{enclosingFunction.Name}` requires sampling against the bundled implementation, " +
                "which is not yet supported; use `verify` with explicit known-answer vectors",
                seed, 0,
                enclosingFunction.Kind == FunctionKind.Extern
                    ? Decline.ExternTarget
                    : Decline.BodylessTarget);
        }

        var (bindings, refusal) = ResolveBindings(conjecture, hir, seed);
        if (refusal is { } refused) return refused;

        var rng = new Random(unchecked((int)(seed ^ (seed >> 32))));
        var judge = EvaluatedForall.Of(conjecture, enclosingFunction, hir, reuse);
        if (observe) judge.Samples = new(judge.Accepted.Length);
        var counts = new SampleCounts();
        Result result;
        judge.BeginSession();
        try { result = RunCases(bindings, conjecture, seed, caseCount, creditOutcomes, rng, judge, counts); }
        finally { judge.EndSession(); }
        return result with
        {
            Measurement = new(counts.Attempts, counts.Excluded, counts.Lost, judge.Executions, judge.Reused, judge.Accepted)
                { Observations = judge.Samples?.Observations },
        };
    }

    private sealed class SampleCounts
    {
        public int Attempts;
        public int Excluded;
        public int Lost;
    }

    /// <summary>Whether a draw is a value of a constrained alias. A check that cannot run leaves the answer to the
    /// judge, which counts the draw.</summary>
    private static bool Fits(ValueGen? narrow, object value, EvaluatedForall judge)
    {
        if (narrow is null) return true;
        try
        {
            return judge.Admits(narrow, value);
        }
        catch (Exception unevaluated) when (unevaluated is not OperationCanceledException && OperationalReason(unevaluated) is null)
        {
            return true;
        }
    }

    private static IReadOnlyList<object> AdmittedOf(ValueGen? narrow, IReadOnlyList<object> boundaries, EvaluatedForall judge)
    {
        if (narrow is null) return boundaries;
        var admitted = boundaries.Where(value => Fits(narrow, value, judge)).ToList();
        return admitted.Count > 0 ? admitted : boundaries;
    }

    private static Result RunCases(List<DrawnBinding> bindings, BoundForall conjecture, ulong seed,
        int caseCount, bool creditOutcomes, Random rng, EvaluatedForall judge, SampleCounts counts)
    {
        var boundaries = bindings
            .Select(b => AdmittedOf(b.Narrow, BoundariesFor(b.TypeName, b.AliasChecks), judge))
            .ToList();
        var sweepRadix = boundaries.Count == 0
            ? 0
            : boundaries.Max(b => b.Count - 1);
        var ranked = Enumerable.Range(0, bindings.Count)
            .Where(i => boundaries[i].Count > 0)
            .OrderByDescending(i => boundaries[i].Count)
            .ThenBy(i => i)
            .ToList();
        var crossedIndex = new int[bindings.Count];
        System.Array.Fill(crossedIndex, -1);
        for (int rank = 0; rank < ranked.Count; rank++) crossedIndex[ranked[rank]] = rank;
        var crossedCount = ranked.Count;
        var phaseCases = BoundaryPhaseLength(sweepRadix, crossedCount);

        var limit = Math.Clamp(caseCount, 0, DefaultCaseCount / 4);
        var examples = Examples(conjecture, judge, limit).ToList();
        var comparisons = ComparisonInputs(conjecture, bindings, limit);
        var comparisonCount = comparisons.Length == 0 ? 0 : comparisons.Max(values => values.Count);
        var prefix = examples.Count + comparisonCount;
        var casesRun = 0;
        var bindingUnevaluated = 0;
        string? rejectedFilter = null;
        var recordExhausted = 0;
        for (int caseIdx = 0; caseIdx < caseCount; caseIdx++)
        {
            counts.Attempts++;
            var comparison = caseIdx - examples.Count;
            var drawIndex = caseIdx - prefix;
            var assignment = comparison < 0 ? examples[caseIdx] : new Dictionary<string, object>(StringComparer.Ordinal);
            var drawn = true;
            try
            {
                for (int bindingIdx = 0; comparison >= 0 && bindingIdx < bindings.Count && drawn; bindingIdx++)
                {
                    var binding = bindings[bindingIdx];
                    var candidates = comparisons[bindingIdx];
                    if (drawIndex < 0 && candidates.Count > 0)
                    {
                        assignment[binding.Name] = candidates[comparison % candidates.Count];
                        continue;
                    }
                    if (binding.Composite is { } composite)
                    {
                        var budget = RecordDrawBudget;
                        if (DrawValue(composite, rng, judge.Admits, ref budget, drawIndex) is { } value)
                            assignment[binding.Name] = value;
                        else
                            drawn = false;
                        continue;
                    }
                    var draw = Draw(
                        binding.TypeName, boundaries[bindingIdx], rng,
                        Math.Max(0, drawIndex), crossedIndex[bindingIdx], crossedCount, sweepRadix);
                    for (var retry = 0; retry < NarrowDrawBudget && !Fits(binding.Narrow, draw, judge); retry++)
                    {
                        draw = boundaries[bindingIdx].Count > 0 && rng.Next(0, 3) == 0
                            ? boundaries[bindingIdx][rng.Next(0, boundaries[bindingIdx].Count)]
                            : Generators[binding.TypeName].Random(rng);
                    }
                    assignment[binding.Name] = draw;
                }
            }
            catch (Exception generatorFault)
            {
                counts.Lost++;
                return new Result(Outcome.Unverified,
                    $"the generator could not draw case {caseIdx}: "
                    + CoreEvaluationRefusal.Told(generatorFault),
                    seed, casesRun, Reason: OperationalReason(generatorFault));
            }
            if (!drawn)
            {
                counts.Lost++;
                recordExhausted++;
                continue;
            }

            var verdict = judge.Judge(assignment);
            switch (verdict.Kind)
            {
                case CaseKind.Excluded:
                case CaseKind.Unreached:
                    counts.Excluded++;
                    continue;
                case CaseKind.BindingUnevaluated:
                    counts.Lost++;
                    bindingUnevaluated++;
                    continue;
                case CaseKind.FilterRejected:
                    counts.Lost++;
                    rejectedFilter ??= $"a call in the `where` clause rejected at case {caseIdx}: {FormatAssignment(assignment)}";
                    continue;
                case CaseKind.FilterDefect:
                    return EscapedSample(verdict.Escape!, seed, casesRun, true,
                        $"in the `where` clause at case {caseIdx}", "; " + FormatAssignment(assignment))
                        with { InFilter = true };
                case CaseKind.Held:
                    casesRun++;
                    continue;
                case CaseKind.Fails:
                    casesRun++;
                    return new Result(Outcome.Failed,
                        $"counter-example at case {caseIdx}: "
                        + FormatAssignment(assignment) + Excluded(bindingUnevaluated, recordExhausted),
                        seed, casesRun) { AcceptedPerAssertion = judge.Accepted };
                case CaseKind.LandingThrew:
                {
                    var thrown = (LandingThrewException)verdict.Escape!;
                    var validation = new ThrownValidation(
                        thrown.Type.Name,
                        AstShape.Format(thrown.Check.Rejects),
                        thrown.Check.Label);
                    return new Result(Outcome.Failed,
                        $"counter-example at case {caseIdx}: {thrown.Message}; "
                        + FormatAssignment(assignment) + Excluded(bindingUnevaluated, recordExhausted),
                        seed, casesRun + 1, LandingThrew: true, ThrownValidation: validation);
                }
                default:
                    if (DefectOf(verdict.Escape!) is null) counts.Lost++;
                    return EscapedSample(
                        verdict.Escape!, seed, casesRun + (verdict.Counted ? 1 : 0), verdict.Counted,
                        $"at case {caseIdx}",
                        "; " + FormatAssignment(assignment) + Excluded(bindingUnevaluated, recordExhausted));
            }
        }

        var minimum = judge.Accepted.Length == 0 ? 0 : judge.Accepted.Min();
        string Summary() => Counts(judge.Accepted);
        if (rejectedFilter is not null)
            return new Result(Outcome.Unverified, $"{rejectedFilter}; {Summary()}", seed, minimum,
                Reason: VerificationFailureReason.SolverIncomplete) { AcceptedPerAssertion = judge.Accepted };
        if (minimum == 0)
        {
            var cause = caseCount == 0 ? "no assertions were evaluated (caseCount = 0)"
                : casesRun == 0 ? $"no assertions were evaluated in {caseCount} attempted samples"
                : $"some assertions were not evaluated in {caseCount} attempted samples";
            return new Result(Outcome.Refused,
                $"{cause}, seed 0x{seed:X8}; {Summary()}{Excluded(bindingUnevaluated, recordExhausted)}",
                seed, 0, casesRun == 0 ? Decline.NoSampleReached : Decline.AssertionUnreached)
            { AcceptedPerAssertion = judge.Accepted };
        }

        return new Result(Outcome.Verified,
            $"sampled {minimum} cases, seed 0x{seed:X8}, no counter-example"
            + (judge.Accepted.Length > 1 ? "; " + Summary() : "")
            + Excluded(bindingUnevaluated, recordExhausted)
            + Truncated((int)Math.Min(int.MaxValue, (long)phaseCases + prefix), caseCount),
            seed, minimum, Taken: creditOutcomes ? judge.Taken() : null)
        { AcceptedPerAssertion = judge.Accepted };
    }

    internal static string Counts(IReadOnlyList<int> accepted) =>
        "samples per assertion (" + string.Join(", ", accepted.Select((n, i) => $"{i + 1}: {n}")) + ")";

    private static (List<DrawnBinding> Bindings, Result? Refusal) ResolveBindings(
        BoundForall conjecture, BoundModule hir, ulong seed)
    {
        var analysis = hir.Analysis;
        var bindings = new List<DrawnBinding>();
        foreach (var b in conjecture.Bindings)
        {
            // A binding its uses type (#1241, D12) reads the typing pass.
            var range = hir.RangeOf(b);
            if (range is null)
            {
                return ([], new Result(Outcome.Refused,
                    $"binding `{b.Name}` has no resolvable type", seed, 0, Decline.BindingDomain));
            }
            var baseName = analysis.BaseTypeName(range);
            var rangeType = SafeBind(range, analysis);
            if (!Generators.ContainsKey(baseName) && baseName != "String" && rangeType is not null
                && analysis.ResolveBaseType(rangeType)?.Base is { } basis
                && (basis.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
                    ? name == "Option" || VariantDomains.IsBuiltInUnionName(name)
                    : analysis.DeclarationOf(basis)?.Kind is TypeDeclarationKind.Shape or TypeDeclarationKind.Entity or TypeDeclarationKind.Union))
            {
                var built = CompositeFor(rangeType, hir);
                if (built.Gen is null)
                {
                    return ([], new Result(Outcome.Refused,
                        $"binding `{b.Name}` is of type `{range.Format()}`, {built.WhyNot}",
                        seed, 0, Decline.BindingDomain));
                }
                bindings.Add(new DrawnBinding(b.Name, range.Format(),
                    built.Gen is RecordGen { AliasChecks: var narrowed } ? narrowed : [], built.Gen));
                continue;
            }
            if (baseName == "String")
            {
                return ([], new Result(Outcome.Refused,
                    $"binding `{b.Name}` is `String`; raw String is not in the day-one generator set (#279)",
                    seed, 0, Decline.BindingDomain));
            }
            if (!Generators.ContainsKey(baseName))
            {
                return ([], new Result(Outcome.Refused,
                    $"binding `{b.Name}` is of type `{range.Head}` for which no generator exists yet",
                    seed, 0, Decline.BindingDomain));
            }
            IReadOnlyList<BoundCheck> checks = rangeType is null ? [] : hir.Checks(analysis.AliasChecksOf(rangeType));
            bindings.Add(new DrawnBinding(b.Name, baseName, checks,
                Narrow: rangeType is null || checks.Count == 0 ? null : GenFor(rangeType, hir, depth: 0).Gen));
        }
        return (bindings, null);
    }

    internal enum CaseKind { Excluded, BindingUnevaluated, FilterRejected, FilterDefect, Unreached, Held, Fails, LandingThrew, Escaped }

    internal readonly record struct CaseVerdict(CaseKind Kind, bool Counted, Exception? Escape = null, string? Rejection = null);

    // Declared equality (§3.7.5) reads an entity's identity. A row's `is { … }` reads each field, which `everyField` compares.
    private static bool ValueEquals(object a, object b, bool everyField = false)
    {
        if (a is bool ab && b is bool bb) return ab == bb;
        if (a is VariantValue av && b is VariantValue bv)
            return av.Union == bv.Union && av.Variant == bv.Variant
                && (av.Payload ?? []).Count == (bv.Payload ?? []).Count
                && (av.Payload ?? []).Zip(bv.Payload ?? [], (x, y) => ValueEquals(x, y, everyField)).All(same => same);
        if (a is RecordValue ar && b is RecordValue br)
            return ar.TypeName == br.TypeName
                && (!everyField || ar.Declaration == br.Declaration && ar.Fields.Count == br.Fields.Count)
                && ((everyField ? null : ar.EqualityFields) ?? [.. ar.Fields.Keys]).All(field =>
                    ar.Fields.TryGetValue(field, out var left) && br.Fields.TryGetValue(field, out var right)
                    && ValueEquals(left, right, everyField));
        if (a is string ats && b is string bts) return string.Equals(ats, bts, StringComparison.Ordinal);
        if (a is Trulic.Runtime.Option<object?> ao && b is Trulic.Runtime.Option<object?> bo)
            return ao.IsSome == bo.IsSome && (!ao.IsSome || NullableEquals(ao.Value, bo.Value, everyField));
        if (a is MapValue am && b is MapValue bm)
            return am.Entries.Count == bm.Entries.Count
                && am.Entries.All(left => bm.Entries.Any(right =>
                    ValueEquals(left.Key, right.Key, everyField) && NullableEquals(left.Value, right.Value, everyField)));
        if (a is System.Collections.IEnumerable ae && b is System.Collections.IEnumerable be
            && a is not string && b is not string)
        {
            var left = ae.Cast<object?>().ToList();
            var right = be.Cast<object?>().ToList();
            return left.Count == right.Count && left.Zip(right, (x, y) => NullableEquals(x, y, everyField)).All(x => x);
        }
        if (IsExactNumber(a) && IsExactNumber(b))
            return ValueCompare(a, b) == 0;
        // A time, a duration or another host value: the runtime's own equality.
        return Equals(a, b);
    }

    private static bool NullableEquals(object? a, object? b, bool everyField) => a is null ? b is null : b is not null && ValueEquals(a, b, everyField);

    private static bool IsExactNumber(object value) => value is Trulic.Runtime.Rational or BigInteger or decimal or long or int;

    private static int ValueCompare(object a, object b)
    {
        if (a is bool left && b is bool right) return left.CompareTo(right);
        if (a is BigInteger ba && b is BigInteger bb) return ba.CompareTo(bb);
        return ToRational(a).CompareTo(ToRational(b));
    }

    private static Trulic.Runtime.Rational ToRational(object value) => value switch
    {
        Trulic.Runtime.Rational rational => rational,
        BigInteger integer => new Trulic.Runtime.Rational(integer),
        decimal number => Trulic.Runtime.Rational.FromDecimal(number),
        long integer => new Trulic.Runtime.Rational(integer),
        int integer => new Trulic.Runtime.Rational(integer),
        _ => throw new InvalidOperationException("not an exact numeric value"),
    };

    private readonly record struct NumericDomain(
        decimal Min, decimal Max, decimal One, decimal Smallest, bool Fractional);

    private sealed record Generator(
        NumericDomain? Domain,
        Func<Random, object> Random,
        IReadOnlyList<object>? Fixed = null);

    private const int DecimalScaleLimit = 28;

    private static readonly IReadOnlyDictionary<string, Generator> Generators =
        new Dictionary<string, Generator>(StringComparer.Ordinal)
        {
            ["Integer"] = WholeNumber(long.MinValue, long.MaxValue),
            ["Rational"] = new Generator(null,
                rng => RandomRational(rng),
                [new Trulic.Runtime.Rational(0), new Trulic.Runtime.Rational(1, 3),
                 new Trulic.Runtime.Rational(-1, 3), new Trulic.Runtime.Rational(1, 1000003),
                 new Trulic.Runtime.Rational(-1, 1000003), new Trulic.Runtime.Rational(BigInteger.Pow(10, 50)),
                 new Trulic.Runtime.Rational(1000), new Trulic.Runtime.Rational(-1000)]),
            ["Decimal"] = new Generator(
                new NumericDomain(
                    -SmtTypeMapping.DecimalCoefficientBound,
                    SmtTypeMapping.DecimalCoefficientBound,
                    1m,
                    UnitAtScale(DecimalScaleLimit),
                    Fractional: true),
                rng => RandomDecimal(rng)),
            ["Boolean"] = new Generator(null, RandomBoolean, [false, false, true]),
        };

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    private static object RandomBoolean(Random rng) => rng.Next(0, 2) == 0;

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Seeded finite verification samples must replay; no security material is generated.")]
    private static Trulic.Runtime.Rational RandomRational(Random rng) =>
        new Trulic.Runtime.Rational(rng.Next(-1024, 1025), rng.Next(1, 1000004));

    private static Generator WholeNumber(decimal min, decimal max) =>
        new(new NumericDomain(min, max, 1m, 1m, Fractional: false), RandomWholeNumber);

    private static decimal UnitAtScale(int scale)
    {
        var unit = 1m;
        for (var i = 0; i < scale; i++) unit /= 10m;
        return unit;
    }

    internal static IReadOnlyList<string> GeneratedTypeNames => Generators.Keys.ToList();

    internal static IReadOnlyList<object> BoundariesFor(
        string typeName, IReadOnlyList<BoundCheck>? aliasChecks = null)
    {
        if (!Generators.TryGetValue(typeName, out var generator))
            return System.Array.Empty<object>();
        if (generator.Fixed is { } listed) return listed;
        if (generator.Domain is not { } domain) return System.Array.Empty<object>();

        var magnitudes = new List<decimal>
        {
            0m, domain.One, -domain.One,
            domain.Max, domain.Min,
            RootBelow(domain.Max), -RootBelow(domain.Max),
        };
        if (domain.Fractional)
        {
            magnitudes.AddRange([0.5m, -0.5m, domain.Smallest, -domain.Smallest]);
        }
        if (aliasChecks is { Count: > 0 })
        {
            foreach (var literal in AliasBoundLiterals(aliasChecks, domain))
            {
                magnitudes.Add(literal);
                var adjacent = AdjacentStep(literal, domain);
                foreach (var step in domain.One == adjacent
                    ? new[] { domain.One }
                    : new[] { domain.One, adjacent })
                {
                    if (literal <= domain.Max - step) magnitudes.Add(literal + step);
                    if (literal >= domain.Min + step) magnitudes.Add(literal - step);
                }
            }
        }

        var seen = new HashSet<decimal>();
        var drawn = new List<object>();
        foreach (var magnitude in magnitudes)
        {
            if (magnitude < domain.Min || magnitude > domain.Max) continue;
            if (!seen.Add(magnitude)) continue;
            drawn.Add(domain.Fractional ? magnitude : (object)(BigInteger)magnitude);
        }
        return drawn;
    }

    private static decimal AdjacentStep(decimal value, NumericDomain domain)
    {
        var step = domain.Smallest;
        while (step < domain.One && value + step == value) step *= 10m;
        return step;
    }

    private static IEnumerable<decimal> AliasBoundLiterals(
        IReadOnlyList<BoundCheck> checks, NumericDomain domain)
    {
        foreach (var check in checks)
        {
            foreach (var node in SelfAndDescendants(check.Condition))
            {
                if (SignedNumeral(node) is not { } value) continue;
                if (!domain.Fractional && value != decimal.Truncate(value)) continue;
                yield return value;
            }
        }
    }

    private static decimal? SignedNumeral(BoundNode node)
    {
        var current = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
        if (current is BoundUnary unary && HirBinder.Unwrap(unary.Operand) is BoundLiteral inner)
        {
            var value = Numeral(inner);
            return unary.Operator switch
            {
                "-" => value is { } v ? -v : null,
                "+" => value,
                _ => null,
            };
        }
        return current is BoundLiteral literal ? Numeral(literal) : null;
    }

    private static decimal? Numeral(BoundLiteral literal)
    {
        if (literal.Kind is not (LiteralKind.Integer or LiteralKind.Decimal)) return null;
        try { return Trulic.Runtime.Rational.ParseExact(literal.Value).ToDecimalExact(); }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException or OverflowException)
        { return null; }
    }

    private static IEnumerable<BoundNode> SelfAndDescendants(BoundNode root)
    {
        var current = root is BoundExpr expr ? HirBinder.Unwrap(expr) : root;
        yield return current;
        if (current is BoundUnary { Operand: var operand } && HirBinder.Unwrap(operand) is BoundLiteral) yield break;
        foreach (var child in HirWalk.Children(current))
        {
            foreach (var node in SelfAndDescendants(child)) yield return node;
        }
    }

    private static decimal RootBelow(decimal max)
    {
        var magnitude = 1m;
        while (magnitude <= max / magnitude) magnitude *= 10m;
        return magnitude;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    internal static object Draw(
        string typeName,
        IReadOnlyList<object> boundaries,
        Random rng,
        int caseIdx,
        int crossedRank,
        int crossedCount,
        int sweepRadix)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        if (BoundaryIndex(caseIdx, crossedRank, crossedCount, boundaries.Count, sweepRadix)
            is { } boundaryIdx)
        {
            return boundaries[boundaryIdx];
        }
        return Generators.TryGetValue(typeName, out var generator)
            ? generator.Random(rng)
            : throw new InvalidOperationException($"no generator for {typeName}");
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    [SuppressMessage("Performance", "CA1859",
        Justification = "One delegate shape per generator; object is the common return type the sampler's environment holds.")]
    private static object RandomWholeNumber(Random rng) => (BigInteger)rng.Next(-1024, 1025);

    internal static int? BoundaryIndex(
        int caseIdx, int crossedRank, int crossedCount, int count, int sweepRadix)
    {
        if (count <= 0 || caseIdx < 0 || crossedRank < 0) return null;
        if (caseIdx == 0) return 0;

        var nonZero = count - 1;
        if (nonZero <= 0) return null;
        var radix = Math.Max(sweepRadix, nonZero);
        if (caseIdx >= BoundaryPhaseLength(radix, crossedCount)) return null;

        var step = caseIdx - 1;
        var sweep = step / radix;
        var position = step % radix;
        var offset = crossedRank == 0 ? 0 : (sweep / Pow(radix, crossedRank - 1)) % radix;
        return (((position + offset) % radix) % nonZero) + 1;
    }

    internal const int MaxCrossedBindings = 3;

    private static int Pow(int radix, int exponent)
    {
        var value = 1;
        for (var i = 0; i < exponent; i++)
        {
            if (radix != 0 && value > int.MaxValue / radix) return int.MaxValue;
            value *= radix;
        }
        return value;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    private static decimal RandomDecimal(Random rng)
    {
        var coefficient = rng.Next(-1024, 1025);
        var scale = (byte)rng.Next(0, DecimalScaleLimit + 1);
        return new decimal(Math.Abs(coefficient), 0, 0, coefficient < 0, scale);
    }

    private static string FormatAssignment(Dictionary<string, object> a) =>
        string.Join(", ", a.Select(kv => $"{kv.Key} = {Show(kv.Value)}"));

    private sealed record DrawnBinding(
        string Name, string TypeName, IReadOnlyList<BoundCheck> AliasChecks, ValueGen? Composite = null, ValueGen? Narrow = null);

    private abstract record ValueGen
    {
        /// <summary>The type the generator draws values of.</summary>
        public BoundType? Type { get; init; }
    }

    private sealed record ScalarGen(
        string BaseType, IReadOnlyList<BoundCheck> AliasChecks, List<object> Boundaries) : ValueGen;

    private sealed record OptionGen(ValueGen? Held) : ValueGen;

    private sealed record MemberGen(object[] Values) : ValueGen;

    private sealed record UnionGen(IReadOnlyList<(VariantValue Case, ValueGen[] Fields)> Cases) : ValueGen;

    private sealed record ListGen(ValueGen? Element) : ValueGen;

    private sealed record RecordGen(
        string TypeName,
        IReadOnlyList<(string Name, ValueGen Gen)> Fields,
        IReadOnlyList<BoundCheck> Checks,
        IReadOnlyList<string> EqualityFields,
        IReadOnlyList<BoundCheck> AliasChecks) : ValueGen;

    internal const int MaxRecordDepth = 3;

    internal const int MaxDrawnListLength = 3;

    internal const int RecordDrawBudget = 256;

    private const int NarrowDrawBudget = 64;

    /// <summary>The type <paramref name="type"/> binds to; null when it does not bind, or when binding it
    /// throws.</summary>
    private static BoundType? SafeBind(ScopeType type, ModuleAnalysis analysis)
    {
        try
        {
            return type.Bind(analysis);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static BoundRecordDecl? RecordDeclarationOf(BoundType type, BoundModule hir) =>
        hir.Analysis.ResolvedDeclarationOf(type) is { } found
            ? hir.Declaring(found.Module).Node(found.Declaration) as BoundRecordDecl
            : null;

    internal static IReadOnlyList<string> EqualityFieldsOf(BoundRecordDecl declaration) => declaration switch
    {
        BoundEntityDecl entity => entity.Identity,
        BoundShapeDecl shape => [.. shape.Fields.Select(f => f.Name)],
        _ => [],
    };

    private static (ValueGen? Gen, string? WhyNot) CompositeFor(BoundType type, BoundModule hir)
    {
        // Check truncated branches separately so the depth limit cannot hide an unsupported payload.
        var truncated = new Queue<BoundType>();
        var built = GenFor(type, hir, depth: 0, truncated: truncated);
        if (built.Gen is null || truncated.Count == 0) return built;

        // Analysis rules out recursion that grows a type argument (TRULIC2193).
        var seen = new HashSet<string>(StringComparer.Ordinal) { TypeIdentityKey(type) };
        while (truncated.TryDequeue(out var element))
        {
            if (!seen.Add(TypeIdentityKey(element))) continue;
            var check = GenFor(element, hir, depth: 0, truncated: truncated);
            if (check.Gen is null)
                return (null, $"which contains `{element.Name.Format()}`, {check.WhyNot}");
        }
        return built;
    }

    private static (ValueGen? Gen, string? WhyNot) GenFor(BoundType type, BoundModule hir, int depth,
        EquivalenceSeeds? equivalenceSeeds = null, Queue<BoundType>? truncated = null)
    {
        if (depth > MaxRecordDepth)
            return (null, $"which nests records, options or unions deeper than {MaxRecordDepth}");
        var built = GenForType(type, hir, depth, equivalenceSeeds, truncated);
        return built.Gen is { } gen ? (gen with { Type = type }, null) : built;
    }

    private static (ValueGen? Gen, string? WhyNot) GenForType(BoundType type, BoundModule hir, int depth,
        EquivalenceSeeds? equivalenceSeeds, Queue<BoundType>? truncated)
    {
        var analysis = hir.Analysis;
        if (type.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && type.TypeArguments.Count == 1)
        {
            var elementType = type.TypeArguments[0];
            if (depth >= MaxRecordDepth && RecordDeclarationOf(elementType, hir) is not null)
            {
                truncated?.Enqueue(elementType);
                return (new ListGen(null), null);
            }
            var element = GenFor(elementType, hir, depth, equivalenceSeeds, truncated);
            return element.Gen is null ? element : (new ListGen(element.Gen), null);
        }
        if (analysis.ResolveBaseType(type) is not { } resolved)
            return (null, "for which no generator exists yet");
        var baseName = resolved.Base.Identity is BoundTypeIdentity.BuiltIn builtIn ? builtIn.Name : null;
        if (baseName == "String")
            return (null, "which is a raw `String`, not in the day-one generator set (#279)");
        if (baseName is not null && Generators.ContainsKey(baseName))
        {
            var aliasChecks = hir.Checks(analysis.AliasChecksOf(type));
            return (new ScalarGen(baseName, aliasChecks, EquivalenceBoundaries(baseName, aliasChecks, equivalenceSeeds)), null);
        }
        if (baseName is not null && HostScalar.Named(baseName) is { Finite: true } host)
            return (new MemberGen(host.Values), null);
        var basis = resolved.Base;
        if (basis is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var held] })
        {
            var inner = GenFor(held, hir, depth + 1, equivalenceSeeds, truncated);
            return inner.Gen is null ? inner : (new OptionGen(inner.Gen), null);
        }
        // At the last node a direct child rules out that case. An option or list can still be empty.
        // Check the whole type from depth zero so this cutoff cannot hide an unsupported field.
        var last = depth >= MaxRecordDepth - 1;
        (ValueGen? Gen, string? WhyNot) Field(BoundType field)
        {
            if (depth > 0 && StructuralFold.RouteOf(field, basis) is { } route
                && (last || route == StructuralFold.Route.Option && depth + 2 >= MaxRecordDepth))
            {
                truncated?.Enqueue(basis);
                if (route == StructuralFold.Route.Option) return (new OptionGen(null) { Type = field }, null);
                if (route == StructuralFold.Route.List) return (new ListGen(null) { Type = field }, null);
            }
            return GenFor(field, hir, depth + 1, equivalenceSeeds, truncated);
        }
        if (basis.Identity is BoundTypeIdentity.Declared && analysis.DeclarationOf(basis) is { Kind: TypeDeclarationKind.Union } union)
        {
            var domain = analysis.VariantDomainOf(basis, analysis.VariantInjectionScope());
            var cases = CheckCarriers.CasesOf(basis, union, analysis);
            if (domain is null || cases.Count == 0 || cases.Count != domain.EffectiveVariants.Count)
                return (null, "whose full set of cases is unknown");
            var choices = new List<(VariantValue, ValueGen[])>();
            foreach (var item in cases)
            {
                if (domain.Variant(item.Name) is not { } variant
                    || item.Payload.Count != (item.TypeCase ? 1 : variant.Fields.Count))
                    return (null, $"whose case `{item.Name}` has an unresolved payload");
                if (last && item.Payload.Any(f => ModuleAnalysis.SameType(f.Type, basis)))
                {
                    truncated?.Enqueue(basis);
                    continue;
                }
                var fields = new ValueGen[item.Payload.Count];
                for (var i = 0; i < fields.Length; i++)
                {
                    var field = item.Payload[i];
                    var child = Field(field.Type);
                    if (child.Gen is null)
                        return (null, $"whose case `{item.Name}` holds `{field.Type.Name.Format()}`, {child.WhyNot}");
                    fields[i] = child.Gen;
                }
                string[]? names = fields.Length > 1 ? [.. item.Payload.Select(field => field.Member!)] : null;
                choices.Add((new VariantValue(union.Name, item.Name, FieldNames: names), fields));
            }
            if (choices.Count == 0) return (null, "which has no leaf at the sampling depth limit");
            return (new UnionGen(choices), null);
        }
        var declaration = RecordDeclarationOf(type, hir);
        if (declaration is null)
            return (null, "for which no generator exists yet");
        if (declaration.TypeParameters.Length != resolved.Base.TypeArguments.Count)
            return (null, $"which names `{declaration.Name}` without its {declaration.TypeParameters.Length} type argument(s)");

        var drawnFields = new List<(string, ValueGen)>();
        foreach (var field in declaration.Fields)
        {
            var fieldType = analysis.MemberTypeOf(resolved.Base, field.Name);
            var fieldGen = fieldType is null
                ? (null, "for which no generator exists yet")
                : Field(fieldType);
            if (fieldGen.Gen is null)
            {
                return (null,
                    $"whose field `{field.Name}` is of type `{fieldType?.Name.Format() ?? field.Type.Spelling}`, {fieldGen.WhyNot}");
            }
            if (fieldGen.Gen is ScalarGen scalar && declaration.Checks.Length > 0)
                fieldGen = (scalar with { Boundaries = EquivalenceBoundaries(scalar.BaseType, [.. scalar.AliasChecks, .. declaration.Checks], equivalenceSeeds) }, null);
            drawnFields.Add((field.Name, fieldGen.Gen!));
        }
        return (new RecordGen(declaration.Name, drawnFields, declaration.Checks, EqualityFieldsOf(declaration), hir.Checks(analysis.AliasChecksOf(type))), null);
    }

    private static object? DrawValue(ValueGen gen, Random rng, Func<ValueGen, object, bool> admits, ref int budget, int drawIndex = -1)
    {
        while (budget > 0)
        {
            var value = DrawCandidate(gen, rng, admits, ref budget, drawIndex);
            if (value is null || gen is ListGen || admits(gen, value)) return value;
            budget--;
            drawIndex = -1;
        }
        return null;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Verification inputs must reproduce from a seed.")]
    private static object? DrawCandidate(ValueGen gen, Random rng, Func<ValueGen, object, bool> admits, ref int budget, int drawIndex)
    {
        int PickCase(int count) => drawIndex >= 0 && drawIndex < count ? drawIndex : rng.Next(count);

        switch (gen)
        {
            case ScalarGen scalar:
                return scalar.Boundaries.Count > 0 && rng.Next(0, 3) == 0
                    ? scalar.Boundaries[rng.Next(0, scalar.Boundaries.Count)]
                    : Generators[scalar.BaseType].Random(rng);
            case MemberGen members:
                return members.Values[PickCase(members.Values.Length)];
            case OptionGen option:
                if (option.Held is null || PickCase(2) == 0)
                    return Option.None<object?>();
                return DrawValue(option.Held, rng, admits, ref budget) is { } held ? Option.Some<object?>(held) : null;
            case UnionGen union:
            {
                var (variant, fields) = union.Cases[PickCase(union.Cases.Count)];
                if (fields.Length == 0) return variant;
                var payload = new object[fields.Length];
                for (var i = 0; i < fields.Length; i++)
                {
                    if (DrawValue(fields[i], rng, admits, ref budget) is not { } item) return null;
                    payload[i] = item;
                }
                return variant with { Payload = payload };
            }
            case ListGen list:
            {
                var items = new List<object>();
                if (list.Element is null) return items;
                var length = rng.Next(0, MaxDrawnListLength + 1);
                for (var i = 0; i < length; i++)
                {
                    if (DrawValue(list.Element, rng, admits, ref budget) is not { } item) return null;
                    items.Add(item);
                }
                return items;
            }
            case RecordGen record:
            {
                var fields = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var (name, fieldGen) in record.Fields)
                {
                    if (DrawValue(fieldGen, rng, admits, ref budget) is not { } field) return null;
                    fields[name] = field;
                }
                return new RecordValue(record.TypeName, fields, record.EqualityFields);
            }
            default:
                throw new InvalidOperationException($"no generator for {gen.GetType().Name}");
        }
    }

    internal sealed record VariantValue(string Union, string Variant, IReadOnlyList<object>? Payload = null,
        IReadOnlyList<string>? FieldNames = null)
    {
        public override string ToString() => Payload is null ? Variant : Format(Variant, FieldNames, [.. Payload.Select(Show)]);

        internal static string Format(string variant, IReadOnlyList<string>? names, IReadOnlyList<string> values) =>
            values.Count switch
            {
                0 => variant,
                > 1 when names is not null =>
                    $"{variant} {{ {string.Join(", ", values.Select((value, i) => $"{names[i]}: {value}"))} }}",
                _ => $"{variant}({string.Join(", ", values)})",
            };
    }

    /// <summary>A map value: its entries, compared regardless of order.</summary>
    internal sealed record MapValue(IReadOnlyList<KeyValuePair<object, object?>> Entries)
    {
        public override string ToString() =>
            $"Map {{ {string.Join(", ", Entries.Select(entry => $"{Show(entry.Key)}: {Show(entry.Value)}"))} }}";
    }

    internal sealed record RecordValue(
        string TypeName, IReadOnlyDictionary<string, object> Fields, IReadOnlyList<string>? EqualityFields = null)
    {
        // A trait can return two concrete declarations with the same short name.
        internal string? Declaration { get; init; }

        public override string ToString() =>
            $"{TypeName} {{ {string.Join(", ", Fields.Select(f => $"{f.Key}: {Show(f.Value)}"))} }}";
    }

    /// <summary>The value as a source writes it, so two values that differ do not look alike.</summary>
    internal static string Show(object? value) => value switch
    {
        RecordValue record => record.ToString(),
        string text => ModelText.Shown(text),
        bool flag => flag ? "true" : "false",
        Trulic.Runtime.Option<object?> { IsSome: true } option => $"Some({Show(option.Value)})",
        _ when HostScalar.Of(value) is { } scalar => scalar.Literal(value!),
        System.Collections.IEnumerable items =>
            $"[{string.Join(", ", items.Cast<object?>().Select(Show))}]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    internal static bool UsesFractional(BoundTypeRef type, ModuleAnalysis analysis) =>
        UsesFractional(ScopeType.Of(type), analysis);

    internal static bool UsesFractional(ScopeType type, ModuleAnalysis analysis)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Walk(BoundType bound)
        {
            if (analysis.ResolveBaseType(bound)?.Base is not { } resolved) return false;
            if (resolved.Identity is BoundTypeIdentity.BuiltIn { Name: "Rational" or "Decimal" }) return true;
            if (!seen.Add(resolved.Identity + ":" + resolved.Name.Format())) return false;
            if (resolved.TypeArguments.Any(Walk)) return true;
            if (analysis.DeclarationOf(resolved) is not { } found) return false;
            return found.Declaration is Compiler.Syntax.Views.RecordDeclarationSyntax record
                && record.Fields.Any(field => field.Name is { } fieldName && analysis.MemberTypeOf(resolved, fieldName) is { } child && Walk(child));
        }
        return type.Bind(analysis) is { } bound && Walk(bound);
    }
}

internal sealed class LandingThrewException : Exception
{
    private LandingThrewException(CheckedType type, BoundCheck check, object value, Exception cause)
        : base($"`{ConjectureSampler.Show(value)}` lands as a {type.Name} and fails `{AstShape.Format(check.Condition)}`, "
            + "and the function does not carry that rejection, so the host throws", cause)
    {
        Type = type;
        Check = check;
    }

    public CheckedType Type { get; }

    public BoundCheck Check { get; }

    /// <summary>The landing <paramref name="landing"/> failed in a body that does not carry it.</summary>
    internal static LandingThrewException Of(SampleLanding landing) =>
        new(landing.Failure.Type, landing.Failure.Check, SampleValues.FromEvaluator(landing.Failure.Value) ?? "", landing.Failure.Thrown);
}
