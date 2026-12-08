using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    public const int DefaultCaseCount = 200;

    public enum Outcome
    {
        Verified,   // No counter-example in any sample; reports evaluated case count and seed
        Failed,     // A sample produced a counter-example
        Unverified, // Interpreter could not evaluate (out-of-scope construct)
        Refused,    // Sampler declined; `Decline` says which of the four declines it was
    }

    public enum Decline
    {
        ExternTarget,

        BodylessTarget,

        BindingDomain,

        NoSampleReached,
    }

    public readonly record struct Result(
        Outcome Outcome,
        string Detail,
        ulong Seed,
        int CasesRun,
        Decline? Declined = null,
        IReadOnlyList<Coverage.OutcomeKey>? Taken = null,
        bool LandingThrew = false,
        VerificationFailureReason? Reason = null);

    public static Result Sample(
        ForallBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ulong seed,
        int caseCount = DefaultCaseCount)
        => Sample(
            conjecture, enclosingFunction, module, ModuleAnalysis.Build(module), seed, caseCount,
            RejectionSites.HandlingFormsByLocation(UfcsRewriter.RewriteModule(
                module, calleeEmits: UfcsRewriter.BuildCalleeEmits([module]))));

    internal static Result Sample(
        ForallBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ulong seed,
        int caseCount = DefaultCaseCount,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms = null)
    {
        ArgumentNullException.ThrowIfNull(conjecture);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        return RunGuarded(
            seed, () => SampleCore(conjecture, enclosingFunction, module, analysis, seed, caseCount, handlingForms));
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
                + $"{escaped.GetType().Name}: {escaped.Message}",
                seed, 0, Reason: OperationalReason(escaped));
        }
    }

    internal const string ExclusionMarker = "sample(s) left out";

    private static string Excluded(int count, int recordExhausted = 0) =>
        (count == 0
            ? ""
            : $"; {count} {ExclusionMarker} — the domain filter could not be evaluated on them")
        + (recordExhausted == 0
            ? ""
            : $"; {recordExhausted} {ExclusionMarker} — no record drawn within the budget passed its checks");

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

    internal static DefectKind? DefectOf(Exception escaped) => escaped switch
    {
        DefectException defect => defect.Kind,
        _ => RuntimeDefects.KindOf(escaped),
    };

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
                $"defect ({kind.Label()}) {site}: {escaped.Message}{witness}",
                seed, counted ? casesRun : casesRun + 1)
            : new Result(Outcome.Unverified,
                $"interpreter could not evaluate {site}: "
                + $"{escaped.GetType().Name}: {escaped.Message}{witness}",
                seed, casesRun, Reason: OperationalReason(escaped));
    }

    internal static VerificationFailureReason? OperationalReason(Exception exception) =>
        exception is EncoderResourceException || Trulic.Runtime.Verification.VerificationContext.IsOperationalFailure(exception)
            ? VerificationFailureReason.OperationalResourceFailure : null;

    private static Result SampleCore(
        ForallBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ulong seed,
        int caseCount,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms)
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

        var functionsByName = analysis.FunctionsByName;
        var (bindings, refusal) = ResolveBindings(conjecture, analysis, seed);
        if (refusal is { } refused) return refused;

        var rng = new Random(unchecked((int)(seed ^ (seed >> 32))));
        var interpreter = new Interpreter(enclosingFunction, functionsByName, handlingForms, analysis);
        var boundaries = bindings
            .Select(b => BoundariesFor(b.TypeName, b.AliasChecks))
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

        var casesRun = 0;
        var filterUnevaluated = 0;
        var recordExhausted = 0;
        for (int caseIdx = 0; caseIdx < caseCount; caseIdx++)
        {
            var assignment = new Dictionary<string, object>(StringComparer.Ordinal);
            var drawn = true;
            try
            {
                for (int bindingIdx = 0; bindingIdx < bindings.Count && drawn; bindingIdx++)
                {
                    var binding = bindings[bindingIdx];
                    if (binding.Record is { } record)
                    {
                        var budget = RecordDrawBudget;
                        if (DrawValue(record, rng, interpreter, ref budget) is { } value)
                            assignment[binding.Name] = value;
                        else
                            drawn = false;
                        continue;
                    }
                    assignment[binding.Name] = Draw(
                        binding.TypeName, boundaries[bindingIdx], rng,
                        caseIdx, crossedIndex[bindingIdx], crossedCount, sweepRadix);
                }
            }
            catch (Exception generatorFault)
            {
                return new Result(Outcome.Unverified,
                    $"the generator could not draw case {caseIdx}: "
                    + $"{generatorFault.GetType().Name}: {generatorFault.Message}",
                    seed, casesRun, Reason: OperationalReason(generatorFault));
            }
            if (!drawn)
            {
                recordExhausted++;
                continue;
            }

            var verdict = JudgeCase(conjecture, enclosingFunction, analysis, bindings, assignment, interpreter);
            switch (verdict.Kind)
            {
                case CaseKind.Excluded:
                case CaseKind.Unreached:
                    continue;
                case CaseKind.FilterUnevaluated:
                    filterUnevaluated++;
                    continue;
                case CaseKind.Held:
                    casesRun++;
                    continue;
                case CaseKind.Fails:
                    casesRun++;
                    return new Result(Outcome.Failed,
                        $"counter-example at case {caseIdx}: "
                        + FormatAssignment(assignment) + Excluded(filterUnevaluated, recordExhausted),
                        seed, casesRun);
                case CaseKind.LandingThrew:
                    return new Result(Outcome.Failed,
                        $"counter-example at case {caseIdx}: {verdict.Escape!.Message}; "
                        + FormatAssignment(assignment) + Excluded(filterUnevaluated, recordExhausted),
                        seed, casesRun + 1, LandingThrew: true);
                default:
                    return EscapedSample(
                        verdict.Escape!, seed, casesRun + (verdict.Counted ? 1 : 0), verdict.Counted,
                        $"at case {caseIdx}",
                        "; " + FormatAssignment(assignment) + Excluded(filterUnevaluated, recordExhausted));
            }
        }

        if (casesRun == 0)
        {
            var hasFilter = conjecture.Where is not null
                || enclosingFunction.Checks.Count > 0
                || bindings.Exists(b => b.AliasChecks.Count > 0 || b.Record is { HasChecks: true });
            var cause = hasFilter
                ? $"where clause / check constraints rejected all {caseCount} attempted samples"
                : $"no samples were drawn (caseCount = {caseCount})";
            return new Result(Outcome.Refused,
                $"{cause}, seed 0x{seed:X8}; no assertions were evaluated{Excluded(filterUnevaluated, recordExhausted)}",
                seed, 0, Decline.NoSampleReached);
        }

        return new Result(Outcome.Verified,
            $"sampled {casesRun} cases, seed 0x{seed:X8}, no counter-example"
            + Excluded(filterUnevaluated, recordExhausted) + Truncated(phaseCases, caseCount),
            seed, casesRun, Taken: interpreter.TakenInBody());
    }

    private static (List<DrawnBinding> Bindings, Result? Refusal) ResolveBindings(
        ForallBlock conjecture, ModuleAnalysis analysis, ulong seed)
    {
        var bindings = new List<DrawnBinding>();
        foreach (var b in conjecture.Bindings)
        {
            // A binding its uses type (#1241, D12) reads the typing pass.
            var typeRef = ForallBindingTypes.Resolved(b, analysis.Typed);
            if (typeRef is null)
            {
                return ([], new Result(Outcome.Refused,
                    $"binding `{b.Name}` has no resolvable type", seed, 0, Decline.BindingDomain));
            }
            var baseName = analysis.BaseTypeName(typeRef);
            if (!Generators.ContainsKey(baseName) && baseName != "String"
                && RecordDeclarationOf(typeRef, analysis) is not null)
            {
                var built = analysis.BindType(typeRef) is { } boundType
                    ? GenFor(boundType, analysis, depth: 0)
                    : (Gen: null, WhyNot: "for which no generator exists yet");
                if (built.Gen is null)
                {
                    return ([], new Result(Outcome.Refused,
                        $"binding `{b.Name}` is of type `{typeRef.Format()}`, {built.WhyNot}",
                        seed, 0, Decline.BindingDomain));
                }
                bindings.Add(new DrawnBinding(b.Name, typeRef.Format(),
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
                    $"binding `{b.Name}` is of type `{typeRef.Name}` for which no generator exists yet",
                    seed, 0, Decline.BindingDomain));
            }
            bindings.Add(new DrawnBinding(b.Name, baseName, analysis.AliasChecksOf(typeRef)));
        }
        return (bindings, null);
    }

    internal enum CaseKind { Excluded, FilterUnevaluated, Unreached, Held, Fails, LandingThrew, Escaped }

    internal readonly record struct CaseVerdict(CaseKind Kind, bool Counted, Exception? Escape = null);

    private static CaseVerdict JudgeCase(
        ForallBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleAnalysis analysis,
        List<DrawnBinding> bindings,
        Dictionary<string, object> assignment,
        Interpreter interpreter)
    {
        var counted = false;
        try
        {
            try
            {
                if (!SatisfiesAliasChecks(bindings, assignment, interpreter))
                    return new(CaseKind.Excluded, Counted: false);
                if (conjecture.Where is not null)
                {
                    var w = interpreter.Eval(conjecture.Where, assignment);
                    if (w is not bool wb || !wb) return new(CaseKind.Excluded, Counted: false);
                }
            }
            catch (Exception filterEscape) when (DefectOf(filterEscape) is not null)
            {
                return new(CaseKind.FilterUnevaluated, Counted: false);
            }

            counted = true;
            var anyRowEvaluated = false;
            foreach (var assertion in conjecture.Assertions)
            {
                bool holds;
                try
                {
                    interpreter.BeginJudgedRun();
                            holds = EvaluateAssertion(assertion, enclosingFunction, analysis.Typed, assignment, interpreter);
                }
                catch (SampleRejectedException)
                {
                    continue;
                }
                interpreter.CommitJudgedRun();
                anyRowEvaluated = true;
                if (!holds) return new(CaseKind.Fails, Counted: true);
            }
            return anyRowEvaluated ? new(CaseKind.Held, Counted: true) : new(CaseKind.Unreached, Counted: false);
        }
        catch (SampleRejectedException)
        {
            return new(CaseKind.Excluded, Counted: false);
        }
        catch (LandingThrewException threw)
        {
            return new(CaseKind.LandingThrew, counted, threw);
        }
        catch (Exception escaped)
        {
            return new(CaseKind.Escaped, counted, escaped);
        }
    }

    private static bool SatisfiesAliasChecks(
        List<DrawnBinding> bindings,
        Dictionary<string, object> assignment,
        Interpreter interp)
    {
        foreach (var (name, _, aliasChecks, _) in bindings)
        {
            if (aliasChecks.Count == 0) continue;
            var valueEnv = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["value"] = assignment[name],
            };
            foreach (var clause in aliasChecks)
            {
                var v = interp.Eval(clause.Condition, valueEnv);
                if (v is not bool vb)
                {
                    throw new InterpreterUnknownException(
                        $"alias check on binding `{name}` did not evaluate to a boolean");
                }
                if (!vb) return false;
            }
        }
        return true;
    }

    private static bool EvaluateAssertion(
        VerifyAssertion assertion,
        FunctionDecl fn,
        TypedModule typed,
        Dictionary<string, object> binding,
        Interpreter interp)
    {
        var slots = TransitionClaimFunctions.IsHidden(fn) && assertion.Inputs.Count == fn.Params.Count
            ? assertion.Inputs
                .Select((input, i) => new RowSlot(input, fn.Params[i].Type, null, fn.Params[i].Name, RowSlotKind.Parameter))
                .ToList()
            : typed.RowSlotsOf(assertion).Where(slot => slot.Declared is not null).ToList();
        if (slots.Count != assertion.Inputs.Count
            || slots.Count(slot => slot.Kind == RowSlotKind.Parameter) != fn.Params.Count)
        {
            throw new InterpreterUnknownException(
                $"assertion tuple has {assertion.Inputs.Count} input(s) but function expects "
                + $"{fn.Params.Count} parameter input(s) and optional declared capabilities");
        }

        var callEnv = new Dictionary<string, object>(StringComparer.Ordinal);
        var ownedCollations = new List<Runtime.Collation>();
        try
        {
            foreach (var slot in slots)
            {
                var value = interp.Eval(slot.Input, binding);
                if (slot.Kind == RowSlotKind.Capability)
                {
                    var capability = Capabilities.Resolve(slot.Name);
                    if (!string.Equals(capability, "Collation", StringComparison.Ordinal)
                        || value is not string identifier)
                        throw new InterpreterUnknownException($"capability `{slot.Name}` is out of scope for sampling");
                    var collation = Runtime.Collation.For(identifier);
                    ownedCollations.Add(collation);
                    callEnv[capability!] = collation;
                }
                else
                {
                    callEnv[slot.Name] = value;
                }
            }
            if (fn.Capabilities.Any(capability =>
                    string.Equals(Capabilities.Resolve(capability), "Collation", StringComparison.Ordinal))
                && !callEnv.ContainsKey("Collation"))
                callEnv["Collation"] = Runtime.Verification.CanonicalCapabilityDefaults.Collation;

            object lhs;
            interp.Enter(fn);
            try
            {
                Interpreter.RequireChecksPass(fn, callEnv, interp);
                interp.MarkBodyEntered();
                lhs = interp.EvalBlock(fn.Body ?? throw new InterpreterUnknownException(
                    $"function `{fn.Name}` has no body"), callEnv);
            }
            finally
            {
                interp.Leave();
            }

            if (assertion.Expected.EqualityValue is { } expected)
            {
                var rhs = interp.Eval(expected, binding);
                return Compare(lhs, rhs, assertion.Expected.ComparisonOp);
            }

            if (assertion.Expected.PatternItems is { Count: > 0 } items
                && items.All(item => item is { Predicate: not null, Field: null }))
            {
                var holds = true;
                // Every predicate's call checks contribute to the row's domain.
                foreach (var item in items)
                    holds &= interp.EvalPredicate(item.Predicate!, fn.ReturnType, lhs, binding);
                return holds;
            }

            throw new InterpreterUnknownException("non-equality / non-comparison expectations are out of scope for the sampler");
        }
        finally
        {
            foreach (var collation in ownedCollations)
                collation.Dispose();
        }
    }

    private static bool Compare(object lhs, object rhs, string op)
    {
        if (op == "==") return ValueEquals(lhs, rhs);
        if (op == "!=") return !ValueEquals(lhs, rhs);
        var cmp = ValueCompare(lhs, rhs);
        return op switch
        {
            "<" => cmp < 0,
            "<=" => cmp <= 0,
            ">" => cmp > 0,
            ">=" => cmp >= 0,
            _ => throw new InterpreterUnknownException($"unsupported op `{op}`"),
        };
    }

    private static bool ValueEquals(object a, object b)
    {
        if (a is bool ab && b is bool bb) return ab == bb;
        if (a is NoneValue && b is NoneValue) return true;
        if (a is NoneValue || b is NoneValue) return false;
        if (a is SomeValue asv && b is SomeValue bsv) return ValueEquals(asv.Value, bsv.Value);
        if (a is SomeValue || b is SomeValue) return false;
        if (a is VariantValue av && b is VariantValue bv)
            return av.Union == bv.Union && av.Variant == bv.Variant
                && (av.Payload ?? []).Count == (bv.Payload ?? []).Count
                && (av.Payload ?? []).Zip(bv.Payload ?? [], ValueEquals).All(same => same);
        if (a is RecordValue ar && b is RecordValue br)
            return ar.TypeName == br.TypeName
                && (ar.EqualityFields ?? [.. ar.Fields.Keys]).All(field =>
                    ar.Fields.TryGetValue(field, out var left) && br.Fields.TryGetValue(field, out var right)
                    && ValueEquals(left, right));
        if (a is string ats && b is string bts) return string.Equals(ats, bts, StringComparison.Ordinal);
        if (a is System.Collections.IEnumerable ae && b is System.Collections.IEnumerable be
            && a is not string && b is not string)
        {
            var left = ae.Cast<object?>().ToList();
            var right = be.Cast<object?>().ToList();
            return left.Count == right.Count
                && left.Zip(right, (x, y) => x is null ? y is null : y is not null && ValueEquals(x, y)).All(x => x);
        }
        return ValueCompare(a, b) == 0;
    }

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
        _ => throw new InterpreterUnknownException("not an exact numeric value"),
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
        string typeName, IReadOnlyList<CheckClause>? aliasChecks = null)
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
        IReadOnlyList<CheckClause> checks, NumericDomain domain)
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

    private static decimal? SignedNumeral(AstNode node)
    {
        if (node is UnaryExpr unary && unary.Operand is LiteralExpr inner)
        {
            var value = Numeral(inner);
            return unary.Operator switch
            {
                "-" => value is { } v ? -v : null,
                "+" => value,
                _ => null,
            };
        }
        return node is LiteralExpr literal ? Numeral(literal) : null;
    }

    private static decimal? Numeral(LiteralExpr literal)
    {
        if (literal.Kind is not (LiteralKind.Integer or LiteralKind.Decimal)) return null;
        try { return Trulic.Runtime.Rational.ParseExact(literal.RawValue).ToDecimalExact(); }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException or OverflowException)
        { return null; }
    }

    private static IEnumerable<AstNode> SelfAndDescendants(AstNode root)
    {
        yield return root;
        if (root is UnaryExpr { Operand: LiteralExpr }) yield break;
        foreach (var child in AstWalk.Children(root))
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
        string.Join(", ", a.Select(kv => kv.Value is RecordValue or System.Collections.IList
            ? $"{kv.Key} = {Show(kv.Value)}"
            : FormattableString.Invariant($"{kv.Key} = {kv.Value}")));

    private sealed record DrawnBinding(
        string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks, ValueGen? Record = null);

    private abstract record ValueGen
    {
        public abstract bool HasChecks { get; }
    }

    private sealed record ScalarGen(
        string BaseType, IReadOnlyList<CheckClause> AliasChecks, List<object> Boundaries) : ValueGen
    {
        public override bool HasChecks => AliasChecks.Count > 0;
    }

    private sealed record ListGen(ValueGen? Element) : ValueGen
    {
        public override bool HasChecks => Element?.HasChecks == true;
    }

    private sealed record RecordGen(
        string TypeName,
        IReadOnlyList<(string Name, ValueGen Gen)> Fields,
        IReadOnlyList<CheckClause> Checks,
        IReadOnlyList<string> EqualityFields,
        IReadOnlyList<CheckClause> AliasChecks) : ValueGen
    {
        public override bool HasChecks => Checks.Count > 0 || AliasChecks.Count > 0 || Fields.Any(f => f.Gen.HasChecks);
    }

    internal const int MaxRecordDepth = 3;

    internal const int MaxDrawnListLength = 3;

    internal const int RecordDrawBudget = 256;

    private static AstNode? RecordDeclarationOf(TypeRef type, ModuleAnalysis analysis)
    {
        try
        {
            return analysis.BindType(type) is { } bound ? RecordDeclarationOf(bound, analysis) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static AstNode? RecordDeclarationOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolvedDeclarationOf(type)?.Declaration is (ShapeDecl or EntityDecl) and var declaration
            ? declaration
            : null;

    internal static IReadOnlyList<string> EqualityFieldsOf(AstNode declaration) => declaration switch
    {
        EntityDecl entity => EntityIdentityAnalyzer.ResolveForCodeGen(entity),
        ShapeDecl shape => shape.Fields.Select(f => f.Name).ToList(),
        _ => [],
    };

    private static (ValueGen? Gen, string? WhyNot) GenFor(BoundType type, ModuleAnalysis analysis, int depth, IReadOnlyList<LiteralExpr>? equivalenceLiterals = null)
    {
        if (type.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && type.TypeArguments.Count == 1)
        {
            var elementType = type.TypeArguments[0];
            if (RecordDeclarationOf(elementType, analysis) is not null && depth >= MaxRecordDepth)
                return (new ListGen(null), null);
            var element = GenFor(elementType, analysis, depth, equivalenceLiterals);
            return element.Gen is null ? element : (new ListGen(element.Gen), null);
        }
        if (analysis.ResolveBaseType(type) is not { } resolved)
            return (null, "for which no generator exists yet");
        var baseName = resolved.Base.Identity is BoundTypeIdentity.BuiltIn builtIn ? builtIn.Name : null;
        if (baseName == "String" && equivalenceLiterals is not null)
            return (new FiniteGen(StringBoundaries(equivalenceLiterals), analysis.AliasChecksOf(type), FillStrings: true), null);
        if (equivalenceLiterals is not null && baseName is null
            && analysis.EffectiveVariantsOf(resolved.Base.Type.Name) is { Count: > 0 } variants
            && variants.All(variant => variant.IsPayloadFree))
            return (new FiniteGen(variants.Select(variant => (object)new VariantValue(resolved.Base.Type.Name, variant.Name)).ToArray(), analysis.AliasChecksOf(type)), null);
        if (baseName == "String")
            return (null, "which is a raw `String`, not in the day-one generator set (#279)");
        if (baseName is not null && Generators.ContainsKey(baseName))
        {
            var aliasChecks = analysis.AliasChecksOf(type);
            return (new ScalarGen(baseName, aliasChecks, EquivalenceBoundaries(baseName, aliasChecks, equivalenceLiterals)), null);
        }
        var declaration = RecordDeclarationOf(type, analysis);
        var (fields, checks, typeParams, name) = declaration switch
        {
            ShapeDecl shape => (shape.Fields, shape.Checks, shape.TypeParams, shape.Name),
            EntityDecl entity => (entity.Fields, entity.Checks, entity.TypeParams, entity.Name),
            _ => (null, null, null, null),
        };
        if (declaration is null || fields is null || checks is null || typeParams is null || name is null)
            return (null, "for which no generator exists yet");
        if (depth >= MaxRecordDepth)
            return (null, $"which nests records deeper than {MaxRecordDepth}, past which the sampler draws none");
        if (typeParams.Count != resolved.Base.TypeArguments.Count)
            return (null, $"which names `{name}` without its {typeParams.Count} type argument(s)");

        var drawnFields = new List<(string, ValueGen)>();
        foreach (var field in fields)
        {
            var fieldType = analysis.MemberTypeOf(resolved.Base, field.Name);
            var fieldGen = fieldType is null
                ? (null, "for which no generator exists yet")
                : GenFor(fieldType, analysis, depth + 1, equivalenceLiterals);
            if (fieldGen.Gen is null)
            {
                return (null,
                    $"whose field `{field.Name}` is of type `{(fieldType?.Type ?? field.Type).Format()}`, {fieldGen.WhyNot}");
            }
            if (fieldGen.Gen is ScalarGen scalar && checks.Count > 0)
                fieldGen = (scalar with { Boundaries = EquivalenceBoundaries(scalar.BaseType, [.. scalar.AliasChecks, .. checks], equivalenceLiterals) }, null);
            drawnFields.Add((field.Name, fieldGen.Gen!));
        }
        return (new RecordGen(name, drawnFields, checks, EqualityFieldsOf(declaration), analysis.AliasChecksOf(type)), null);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    private static object? DrawValue(ValueGen gen, Random rng, Interpreter interp, ref int budget)
    {
        switch (gen)
        {
            case FiniteGen finite:
                while (budget > 0)
                {
                    var value = finite.FillStrings && rng.Next(0, 3) != 0
                        ? RandomEquivalenceText(rng) : finite.Values[rng.Next(finite.Values.Count)];
                    if (interp.ChecksHold(finite.Checks, ValueEnv(value))) return value;
                    budget--;
                }
                return null;
            case ScalarGen scalar:
                while (budget > 0)
                {
                    var value = scalar.Boundaries.Count > 0 && rng.Next(0, 3) == 0
                        ? scalar.Boundaries[rng.Next(0, scalar.Boundaries.Count)]
                        : Generators[scalar.BaseType].Random(rng);
                    if (scalar.AliasChecks.Count == 0 || interp.ChecksHold(scalar.AliasChecks, ValueEnv(value)))
                        return value;
                    budget--;
                }
                return null;
            case ListGen list:
            {
                var items = new List<object>();
                if (list.Element is null) return items;
                var length = rng.Next(0, MaxDrawnListLength + 1);
                for (var i = 0; i < length; i++)
                {
                    if (DrawValue(list.Element, rng, interp, ref budget) is not { } item) return null;
                    items.Add(item);
                }
                return items;
            }
            case RecordGen record:
                while (budget > 0)
                {
                    var fields = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var (name, fieldGen) in record.Fields)
                    {
                        if (DrawValue(fieldGen, rng, interp, ref budget) is not { } field) return null;
                        fields[name] = field;
                    }
                    var drawn = new RecordValue(record.TypeName, fields, record.EqualityFields);
                    if (interp.ChecksHold(record.Checks, Interpreter.RecordEnv(drawn))
                        && (record.AliasChecks.Count == 0 || interp.ChecksHold(record.AliasChecks, ValueEnv(drawn))))
                        return drawn;
                    budget--;
                }
                return null;
            default:
                throw new InvalidOperationException($"no generator for {gen.GetType().Name}");
        }
    }

    private static Dictionary<string, object> ValueEnv(object value) =>
        new(StringComparer.Ordinal) { ["value"] = value };

    internal sealed record VariantValue(string Union, string Variant, IReadOnlyList<object>? Payload = null)
    {
        public override string ToString() =>
            Payload is { Count: > 0 } payload
                ? $"{Variant}({string.Join(", ", payload.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)))})"
                : Variant;
    }

    internal sealed record RecordValue(
        string TypeName, IReadOnlyDictionary<string, object> Fields, IReadOnlyList<string>? EqualityFields = null)
    {
        public override string ToString() =>
            $"{TypeName} {{ {string.Join(", ", Fields.Select(f => $"{f.Key}: {Show(f.Value)}"))} }}";
    }

    internal static string Show(object? value) => value switch
    {
        RecordValue record => record.ToString(),
        string text => text,
        System.Collections.IEnumerable items =>
            $"[{string.Join(", ", items.Cast<object?>().Select(Show))}]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    internal abstract record CallOutcome
    {
        private CallOutcome() { }

        public sealed record Returned(object Value) : CallOutcome;

        public sealed record Rejected(
            FunctionDecl Owner, CheckClause Check, IReadOnlyDictionary<string, object> Arguments) : CallOutcome;

        public sealed record Unknown(string Why) : CallOutcome;

        public sealed record LandingRejected(CheckedType Type, CheckClause Check) : CallOutcome;
    }

    internal static CallOutcome EvaluateCall(
        FunctionDecl function,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, object> arguments,
        IReadOnlyDictionary<string, FunctionDecl>? callable = null)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(arguments);
        if (function.Body is null) return new CallOutcome.Unknown("the function has no body");

        var location = function.Location;
        var bindings = function.Params
            .Select(p => (p.Name, analysis.BaseTypeName(p.Type), analysis.AliasChecksOf(p.Type)))
            .ToList();
        var scope = new ForallBlock(
            "row",
            function.Params.Select(p => new ForallBinding(p.Name, p.Type, location)).ToList(),
            null,
            Array.Empty<VerifyAssertion>(),
            Array.Empty<string>(),
            location);
        try
        {
            callable ??= analysis.FunctionsByName;
            var interpreter = new Interpreter(function, callable, handlingForms: null, analysis);
            var env = new Dictionary<string, object>(arguments, StringComparer.Ordinal);
            interpreter.Enter(function);
            foreach (var check in function.Checks)
            {
                if (interpreter.Eval(check.Condition, env) is not bool passed)
                    return new CallOutcome.Unknown($"a check on `{function.Name}` did not evaluate to a boolean");
                if (!passed) return new CallOutcome.Rejected(function, check, env);
            }
            return new CallOutcome.Returned(interpreter.EvalBlock(function.Body, env));
        }
        catch (LandingRejectedException landing)
        {
            return new CallOutcome.LandingRejected(landing.Type, landing.Check);
        }
        catch (SampleRejectedException rejected)
        {
            return new CallOutcome.Rejected(rejected.Owner, rejected.Check, rejected.Arguments);
        }
        catch (LandingThrewException threw)
        {
            return new CallOutcome.Unknown(threw.Message);
        }
        catch (Exception e) when (e is InterpreterUnknownException or DefectException)
        {
            return new CallOutcome.Unknown(e.Message);
        }
    }

    internal static bool UsesFractional(TypeRef type, ModuleAnalysis analysis)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Walk(BoundType bound)
        {
            if (analysis.ResolveBaseType(bound)?.Base is not { } resolved) return false;
            if (resolved.Identity is BoundTypeIdentity.BuiltIn { Name: "Rational" or "Decimal" }) return true;
            if (!seen.Add(resolved.Identity + ":" + resolved.Type.Format())) return false;
            if (resolved.TypeArguments.Any(Walk)) return true;
            var fields = analysis.DeclarationOf(resolved)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            };
            return fields is not null && fields.Any(field => analysis.MemberTypeOf(resolved, field.Name) is { } child && Walk(child));
        }
        return analysis.BindType(type) is { } bound && Walk(bound);
    }

    private sealed class NoneValue
    {
        public static readonly NoneValue Instance = new();
        private NoneValue() { }
        public override string ToString() => "None";
    }

    private sealed record SomeValue(object Value)
    {
        public override string ToString() => $"Some({Show(Value)})";
    }

    private sealed partial class Interpreter
    {
        private readonly FunctionDecl _enclosing;
        private readonly IReadOnlyDictionary<string, FunctionDecl> _functionsByName;
        private readonly IReadOnlyDictionary<SourceLocation, RejectionHandling>? _handlingForms;
        private readonly ModuleAnalysis? _analysis;
        private readonly bool _equivalence;
        private readonly EquivalenceCalls? _equivalenceCalls;
        private readonly bool _directVerify;
        private readonly DirectVerifyCallContext? _directCalls;
        private readonly Func<AstNode, int, bool>? _readsAliasValue;
        private readonly Dictionary<AstNode, (SubjectMemberBindings Bindings, bool AliasResult)> _predicateBindings
            = new(ReferenceEqualityComparer.Instance);
        private (SubjectMemberBindings Bindings, bool AliasResult, object Result)? _predicateSubject;
        private readonly List<FunctionDecl?> _frames = new();

        public Interpreter(
            FunctionDecl enclosing,
            IReadOnlyDictionary<string, FunctionDecl> functionsByName,
            IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms,
            ModuleAnalysis? analysis = null, bool equivalence = false, EquivalenceCalls? equivalenceCalls = null,
            bool directVerify = false, DirectVerifyCallContext? directCalls = null)
        {
            _equivalence = equivalence;
            _equivalenceCalls = equivalenceCalls;
            _directVerify = directVerify;
            _directCalls = directCalls;
            _enclosing = enclosing;
            _functionsByName = functionsByName;
            _handlingForms = handlingForms;
            _analysis = analysis;
            _readsAliasValue = analysis is null ? null : SmtEncoder.AliasValueReadsOf(analysis);
        }

        public void Enter(FunctionDecl function) => _frames.Add(function);

        private void EnterLambda() => _frames.Add(null);

        public void Leave() => _frames.RemoveAt(_frames.Count - 1);

        private readonly HashSet<Coverage.OutcomeKey> _taken = new();
        private readonly HashSet<Coverage.OutcomeKey> _running = new();
        private bool _runEntered;
        private readonly Dictionary<AstNode, Coverage.OutcomeKey> _guardLeaves = new(ReferenceEqualityComparer.Instance);
        private bool _bodyEntered;

        private bool InEnclosingBody
        {
            get
            {
                FunctionDecl? running = null;
                foreach (var frame in _frames)
                {
                    if (frame is null) continue;
                    if (running is not null) return false;
                    running = frame;
                }
                return running is not null
                    && string.Equals(running.Name, _enclosing.Name, StringComparison.Ordinal);
            }
        }

        private void Took(SourceLocation at, BranchSiteKind kind, int outcomeId)
        {
            if (InEnclosingBody) _running.Add(Coverage.OutcomeKey.At(at, kind, outcomeId));
        }

        public void MarkBodyEntered() => _runEntered |= InEnclosingBody;

        public void BeginJudgedRun()
        {
            _running.Clear();
            _runEntered = false;
        }

        public void CommitJudgedRun()
        {
            _taken.UnionWith(_running);
            _bodyEntered |= _runEntered;
            BeginJudgedRun();
        }

        public IReadOnlyList<Coverage.OutcomeKey>? TakenInBody()
        {
            if (!_bodyEntered) return null;
            var sites = Coverage.DecisionSites.Of(_enclosing);
            return [.. _taken
                .Where(key => sites.IndexOf(key) is not null)
                .OrderBy(k => k.Line).ThenBy(k => k.Column).ThenBy(k => k.Kind).ThenBy(k => k.OutcomeId)];
        }

        public object Eval(AstNode node, Dictionary<string, object> env)
        {
            _directCalls?.Step();
            var convert = ConverterFor(ConversionFor(node));
            var value = convert(EvalNode(node, env));
            if (_guardLeaves.Count > 0 && value is bool leafValue && _guardLeaves.TryGetValue(node, out var leaf))
                Took(new SourceLocation(leaf.Line, leaf.Column), leaf.Kind, leaf.OutcomeId + (leafValue ? 1 : 0));
            if (_analysis is not null)
                Land(node, value);
            return value;
        }

        private void Land(AstNode node, object value)
        {
            foreach (var (alias, declaring) in LandingSites.LandingsAt(node, _analysis!))
                LandAt(node, CheckedType.Of(alias), declaring, value, ValueEnv(value));
            if (value is RecordValue built && LandingSites.RecordLandingAt(node, _analysis!) is { } record)
                LandAt(node, record.Record, record.Declaring, value, RecordEnv(built));
        }

        private void LandAt(AstNode site, CheckedType type, ModuleDecl declaring, object value, Dictionary<string, object> checkEnv)
        {
            foreach (var check in type.Checks)
            {
                if (Eval(check.Condition, checkEnv) is not bool holds)
                    throw new InterpreterUnknownException($"a check of `{type.Name}` did not evaluate to a boolean");
                if (holds)
                    continue;
                if (_frames.Count == 0)
                    throw new LandingRejectedException(_enclosing, type, check, checkEnv);
                if (_frames[^1] is { } function && Carries(function, type, declaring, check))
                    throw new LandingRejectedException(function, type, check, checkEnv);
                throw new LandingThrewException(type, check, value, site, InEnclosingBody);
            }
        }

        public static Dictionary<string, object> RecordEnv(RecordValue record)
        {
            var env = new Dictionary<string, object>(record.Fields, StringComparer.Ordinal);
            env.TryAdd("self", record);
            return env;
        }

        public bool ChecksHold(IReadOnlyList<CheckClause> checks, Dictionary<string, object> env)
        {
            foreach (var check in checks)
            {
                object? holds;
                try
                {
                    holds = Eval(check.Condition, env);
                }
                catch (Exception e) when (e is DefectException or SampleRejectedException or LandingThrewException)
                {
                    return false;
                }
                if (holds is not bool passed)
                    throw new InterpreterUnknownException("a check of a drawn value did not evaluate to a boolean");
                if (!passed) return false;
            }
            return true;
        }

        private bool Carries(FunctionDecl function, CheckedType type, ModuleDecl declaring, CheckClause check)
        {
            var analysis = _analysis!;
            var accepted = RejectionChannels.AcceptedAt(
                RejectionChannels.Of(function, analysis.RejectionDomains), type, declaring, analysis);
            var scope = RejectionScope.For(declaring, analysis.VisibleModules.ToList());
            return AliasRejectionKinds.KindOf(check, declaring.Name, type, scope) is { } kind
                && accepted.Any(k => k.SameAs(kind));
        }

        private object EvalCondition(AstNode condition, Dictionary<string, object> env, BranchSiteKind kind = BranchSiteKind.Condition)
        {
            if (kind != BranchSiteKind.Check && condition is not BinaryExpr { Operator: "&&" or "||" }) return Eval(condition, env);
            var leaves = ExpressionEmitter.GuardLeaves(condition);
            try
            {
                for (var i = 0; i < leaves.Count; i++)
                    _guardLeaves[leaves[i]] = Coverage.OutcomeKey.At(condition.Location, kind, 2 * i);
                return Eval(condition, env);
            }
            finally
            {
                foreach (var leaf in leaves) _guardLeaves.Remove(leaf);
            }
        }

        public bool EvalPredicate(AstNode predicate, TypeRef resultType, object result, Dictionary<string, object> env)
        {
            if (!_predicateBindings.TryGetValue(predicate, out var scope))
            {
                var analysis = _analysis!;
                var fields = SubjectMemberBindings.FieldTypes(resultType, analysis);
                scope = (SubjectMemberBindings.Collect(predicate, fields, analysis, analysis.Typed),
                    analysis.BindType(resultType) is { } bound
                        && analysis.ResolveBaseType(bound) is { AliasHops: > 0 });
                _predicateBindings.Add(predicate, scope);
            }

            _predicateSubject = (scope.Bindings, scope.AliasResult, result);
            try
            {
                return Eval(predicate, env) is bool holds
                    ? holds
                    : throw new InterpreterUnknownException("an `is { … }` predicate did not evaluate to Boolean");
            }
            finally
            {
                _predicateSubject = null;
            }
        }

        private object EvalNode(AstNode node, Dictionary<string, object> env)
        {
            if (_analysis?.Typed.Unwraps(node) == true)
                throw new InterpreterUnknownException("a read of an `Option`'s payload under a guard");
            switch (node)
            {
                case MemberAccessExpr member when _readsAliasValue?.Invoke(member, 0) == true:
                    return Eval(member.Object, env);
                case QualifiedIdentifierExpr path when _predicateSubject?.Bindings.Contains(path) == true:
                    return EvalQualifiedPath(path, env, path.Parts.Count);
                case QualifiedIdentifierExpr { Parts.Count: 2 } path
                    when _readsAliasValue?.Invoke(path, 1) == true && env.TryGetValue(path.Parts[0], out var aliased):
                    return aliased;
                case LiteralExpr lit:
                    return EvalLiteral(lit);
                case ListExpr list when _directVerify || _enclosing.Capabilities.Contains("Collation", StringComparer.Ordinal):
                    return list.Elements.Select(element => Eval(element, env)).ToList();
                case SomeExpr some when _directVerify && !some.NoPayload:
                    return new SomeValue(Eval(some.Value, env));
                case NoneExpr when _directVerify:
                    return NoneValue.Instance;
                case IdentifierExpr id:
                    return ReadName(id, id.Name, env);
                case BinaryExpr b:
                    return EvalBinary(b, env);
                case RoundedExpr rounded:
                    return EvalRounded(rounded, env);
                case UnaryExpr u:
                    return EvalUnary(u, env);
                case IfExpr ife:
                    var c = EvalCondition(ife.Condition, env);
                    if (c is not bool cb) throw new InterpreterUnknownException("if condition not bool");
                    Took(ife.Location, BranchSiteKind.If, cb ? 1 : 0);
                    return Eval(cb ? ife.ThenBranch : ife.ElseBranch, env);
                case CallExpr or ConstructExpr when PayloadCaseOf(node, env) is { } built:
                    return new VariantValue(built.Union, built.Case.Name, [.. built.Values.Select(value => Eval(value, env))]);
                case ConstructExpr construct when RecordDeclarationOfNode(construct) is { } declaration:
                    return Construct(construct, declaration, env);
                case WithExpr with:
                    return EvalWith(with, env);
                case CallExpr call:
                    return EvalCall(call, env);
                case MatchExpr match:
                    return EvalMatch(match, env);
                case TableExpr table when _equivalence || _directVerify:
                    return EvalEquivalenceTable(table, env);
                case ReturnStatement ret:
                    return Eval(ret.Value, env);
                case MemberAccessExpr member when ReadField(member, env) is { } field:
                    return field;
                case QualifiedIdentifierExpr q when VariantValueOf(q, env) is { } variant:
                    return variant;
                case QualifiedIdentifierExpr q when _directVerify && TryEvalDirectExample(q, env) is { } exampleVal:
                    return exampleVal;
                case QualifiedIdentifierExpr { Parts.Count: >= 2 } path
                    when env.ContainsKey(path.Parts[0]):
                    return EvalQualifiedPath(path, env, path.Parts.Count);
                default:
                    throw new InterpreterUnknownException($"expression form `{node.GetType().Name}`");
            }
        }

        private VariantValue? VariantValueOf(QualifiedIdentifierExpr q, Dictionary<string, object> env)
        {
            if (q.Parts.Count < 2 || env.ContainsKey(q.Parts[0])) return null;
            var variant = q.Parts[^1];
            var union = q.Parts.Count >= 3 && q.Parts[^2] == "Variants" ? q.Parts[^3] : q.Parts[^2];
            return _analysis?.EffectiveVariantsOf(union) is { } variants
                && variants.Any(v => v.Name == variant && v.IsPayloadFree)
                ? new VariantValue(union, variant)
                : null;
        }

        private PayloadCaseConstruction.Built? PayloadCaseOf(AstNode node, Dictionary<string, object> env) =>
            _analysis is null
                ? null
                : PayloadCaseConstruction.Of(
                    node, _analysis.EffectiveVariantsOf, PayloadCaseConstruction.TableUnionOf(_analysis),
                    PayloadCaseConstruction.CallsOf(_analysis), env.ContainsKey);

        private object? ReadField(MemberAccessExpr member, Dictionary<string, object> env)
        {
            try
            {
                return Member(Eval(member.Object, env), member.MemberName);
            }
            catch (InterpreterUnknownException)
            {
                return null;
            }
        }

        private object? Member(object value, string name) => value switch
        {
            RecordValue record when record.Fields.TryGetValue(name, out var field) => field,
            System.Collections.IList list when name == "Length" => (BigInteger)list.Count,
            string text when name == "Length" => (BigInteger)Trulic.Runtime.TrulicString.Length(text),
            string text when _directVerify && name == "Trim" => Trulic.Runtime.TrulicString.Trim(text),
            System.Collections.IList list when _directVerify && TryEvalDirectListProperty(list, name, out var listProp) => listProp,
            VariantValue vv when _directVerify && vv.Payload is { Count: > 0 } => ReadVariantPayloadField(vv, name),
            _ => null,
        };

        private object? ReadVariantPayloadField(VariantValue vv, string fieldName)
        {
            var fields = _analysis?.EffectiveVariantsOf(vv.Union)
                ?.FirstOrDefault(v => string.Equals(v.Name, vv.Variant, StringComparison.Ordinal))?.PayloadFields;
            if (fields is null || vv.Payload is null) return null;
            for (var i = 0; i < fields.Count && i < vv.Payload.Count; i++)
            {
                if (string.Equals(fields[i], fieldName, StringComparison.Ordinal))
                    return vv.Payload[i];
            }
            return null;
        }

        private AstNode? RecordDeclarationOfNode(ConstructExpr construct)
        {
            if (_analysis is null || construct.OptionAliasWrap) return null;
            if (_analysis.Typed.TypeOf(construct) is { } typed
                && _analysis.DeclarationOf(typed)?.Declaration is (ShapeDecl or EntityDecl) and var declared)
                return declared;
            return RecordDeclarationOf(construct.Type, _analysis);
        }

        private RecordValue Construct(ConstructExpr construct, AstNode declaration, Dictionary<string, object> env)
        {
            var (name, fields) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.Fields),
                EntityDecl entity => (entity.Name, entity.Fields),
                _ => throw new InterpreterUnknownException("record literal of no shape or entity"),
            };
            if (construct.Assignments.Any(a => a.Path.Count != 1 || a.Key is not null))
                throw new InterpreterUnknownException("record literal with a nested path");
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                var assignment = construct.Assignments.FirstOrDefault(a => a.Path[0] == field.Name);
                values[field.Name] = assignment is not null
                    ? Eval(assignment.Value, env)
                    : field.Default is { } fallback
                        ? Eval(fallback, new Dictionary<string, object>(StringComparer.Ordinal))
                        : throw new InterpreterUnknownException($"record literal leaves `{field.Name}` unset");
            }
            return new RecordValue(name, values, EqualityFieldsOf(declaration));
        }

        private RecordValue EvalWith(WithExpr with, Dictionary<string, object> env)
        {
            if (Eval(with.Base, env) is not RecordValue record)
                throw new InterpreterUnknownException("`with` over a value that is not a record");
            var values = new Dictionary<string, object>(record.Fields, StringComparer.Ordinal);
            foreach (var assignment in with.Assignments)
            {
                if (assignment is not FieldAssignment { Path.Count: 1, Key: null } field
                    || !values.ContainsKey(field.Path[0]))
                    throw new InterpreterUnknownException("`with` with a nested path");
                values[field.Path[0]] = Eval(field.Value, env);
            }
            return record with { Fields = values };
        }

        public object EvalBlock(Block block, Dictionary<string, object> env)
        {
            var value = EvalStatementBlock(block, env);
            return ReferenceEquals(value, Fallthrough)
                ? throw new InterpreterUnknownException("block has no trailing value") : value;
        }

        private static readonly object Fallthrough = new();

        private object EvalStatementBlock(Block block, Dictionary<string, object> env)
        {
            var local = new Dictionary<string, object>(env, StringComparer.Ordinal);
            foreach (var stmt in block.Statements)
            {
                switch (stmt)
                {
                    case LetStatement let:
                        local[let.Name] = Eval(let.Value, local);
                        break;
                    case ReturnStatement ret:
                        return Eval(ret.Value, local);
                    case RejectStatement rej when _directVerify:
                        throw new DirectRejectStatementException(
                            rej, _frames.LastOrDefault(frame => frame is not null) ?? _enclosing,
                            new Dictionary<string, object>(local, StringComparer.Ordinal));
                    case IfStatement ifs:
                        var c = EvalCondition(ifs.Condition, local);
                        if (c is not bool cb) throw new InterpreterUnknownException("if condition not bool");
                        Took(ifs.Location, BranchSiteKind.If, cb ? 1 : 0);
                        if (cb)
                        {
                            var value = EvalStatementBlock(ifs.ThenBlock, local);
                            if (!ReferenceEquals(value, Fallthrough)) return value;
                        }
                        else if (ifs.ElseBlock is not null)
                        {
                            var value = EvalStatementBlock(ifs.ElseBlock, local);
                            if (!ReferenceEquals(value, Fallthrough)) return value;
                        }
                        break;
                    case MatchExpr statementMatch:
                        return EvalMatch(statementMatch, local);
                    case ExprStatement { Expression: MatchExpr wrappedMatch }:
                        return EvalMatch(wrappedMatch, local);
                    default:
                        throw new InterpreterUnknownException($"statement `{stmt.GetType().Name}`");
                }
            }
            if (block.TrailingExpr is null)
            {
                return Fallthrough;
            }
            return Eval(block.TrailingExpr, local);
        }

        private object EvalMatch(MatchExpr match, Dictionary<string, object> env)
        {
            var handled = RejectionSites.HandlingOf(match, _handlingForms)?.Errors;
            if (handled is not null)
                throw new InterpreterUnknownException(
                    $"match over a rejecting call, whose arms name the kinds of `{handled.Name}`");
            var subject = Eval(match.Subject, env);

            for (var armIndex = 0; armIndex < match.Arms.Count; armIndex++)
            {
                var arm = match.Arms[armIndex];
                var armEnv = env;
                if (ExpressionTypes.TopBinder(arm.Pattern) is { } binder)
                    armEnv = new Dictionary<string, object>(env, env.Comparer) { [binder.Name] = subject };
                else
                {
                    var bindings = new Dictionary<string, object>(env, env.Comparer);
                    if (!PatternTakes(arm.Pattern, subject, bindings)) continue;
                    armEnv = bindings;
                }
                if (arm.Guard is not null)
                {
                    var leaves = ExpressionEmitter.GuardLeaves(arm.Guard);
                    object guard;
                    try
                    {
                        for (var leaf = 0; leaf < leaves.Count; leaf++)
                            _guardLeaves[leaves[leaf]] = Coverage.OutcomeKey.At(arm.Guard.Location, BranchSiteKind.Guard, 2 * leaf);
                        guard = Eval(arm.Guard, armEnv);
                    }
                    finally
                    {
                        foreach (var leaf in leaves)
                            _guardLeaves.Remove(leaf);
                    }
                    if (guard is not bool taken)
                    {
                        throw new InterpreterUnknownException("match arm `when` guard is not bool");
                    }
                    if (!taken) continue;
                }

                Took(match.Location, BranchSiteKind.Match, armIndex);
                return arm.Body switch
                {
                    ExprStatement statement => Eval(statement.Expression, armEnv),
                    Block block => EvalBlock(block, armEnv),
                    var other => Eval(other, armEnv),
                };
            }

            throw new InterpreterUnknownException(
                "no `match` arm took the subject; the emitted program throws "
                + "`Non-exhaustive match` on this input");
        }

        private bool PatternTakes(AstNode pattern, object subject, Dictionary<string, object> bindings)
        {
            if (ExpressionTypes.IsWildcard(pattern)) return true;

            if (pattern is LiteralExpr literal) return ValueEquals(subject, EvalLiteral(literal));

            if (pattern is QualifiedIdentifierExpr { Parts: [.., var union, "Variants", var name] }
                && subject is VariantValue value)
            {
                return value.Union == union && value.Variant == name;
            }

            if (_directVerify && TryDirectPatternTakes(pattern, subject, bindings, out var matched))
                return matched;

            throw new InterpreterUnknownException(
                $"match arm pattern `{pattern.GetType().Name}`");
        }

        private object EvalLiteral(LiteralExpr lit)
        {
            try
            {
                return lit.Kind switch
                {
                    LiteralKind.Integer or LiteralKind.Decimal => NumericLiteral(lit),
                    LiteralKind.Boolean => lit.RawValue is "true",
                    LiteralKind.String when _equivalence || _directVerify || _enclosing.Capabilities.Contains("Collation", StringComparer.Ordinal) => lit.RawValue,
                    LiteralKind.None when _directVerify => NoneValue.Instance,
                    _ => throw new InterpreterUnknownException($"literal kind {lit.Kind}"),
                };
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw new InterpreterUnknownException(
                    $"literal `{lit.RawValue}` is not a value of its type");
            }
        }

        private object NumericLiteral(LiteralExpr literal)
        {
            var value = Trulic.Runtime.Rational.ParseExact(literal.RawValue);
            var type = _analysis?.Typed.TypeOf(literal)?.Type;
            var name = type is null ? null : _analysis?.BaseTypeName(type);
            return name switch
            {
                "Decimal" => ExactRepresentation(value, asDecimal: true),
                "Rational" => value,
                _ when literal.Kind == LiteralKind.Integer => value.Numerator,
                _ => value,
            };
        }

        private static object ExactRepresentation(Trulic.Runtime.Rational value, bool asDecimal)
        {
            try { return asDecimal ? (object)value.ToDecimalExact() : new BigInteger(value.ToIntegerExact()); }
            catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
            { throw new DefectException(DefectKind.NonRepresentableConversion, exception.Message); }
        }

        private object EvalBinary(BinaryExpr b, Dictionary<string, object> env)
        {
            // Short-circuit boolean operators
            if (b.Operator is "&&" or "and")
            {
                var l = Eval(b.Left, env);
                if (l is not bool lb) throw new InterpreterUnknownException("non-bool && operand");
                if (!lb) return false;
                var r = Eval(b.Right, env);
                return r is bool rb ? rb : throw new InterpreterUnknownException("non-bool && operand");
            }
            if (b.Operator is "||" or "or")
            {
                var l = Eval(b.Left, env);
                if (l is not bool lb) throw new InterpreterUnknownException("non-bool || operand");
                if (lb) return true;
                var r = Eval(b.Right, env);
                return r is bool rb ? rb : throw new InterpreterUnknownException("non-bool || operand");
            }

            var left = Eval(b.Left, env);
            var right = Eval(b.Right, env);

            switch (b.Operator)
            {
                case "+": return Add(left, right);
                case "-": return Sub(left, right);
                case "*": return Mul(left, right);
                case "/": return Div(left, right);  // may raise a division-by-zero defect
                case "==": return ValueEquals(left, right);
                case "!=": return !ValueEquals(left, right);
                case "<": return ValueCompare(left, right) < 0;
                case "<=": return ValueCompare(left, right) <= 0;
                case ">": return ValueCompare(left, right) > 0;
                case ">=": return ValueCompare(left, right) >= 0;
                default: throw new InterpreterUnknownException($"op `{b.Operator}`");
            }
        }

        private Trulic.Runtime.Rational EvalRounded(
            RoundedExpr rounded,
            Dictionary<string, object> env)
        {
            if (!Enum.TryParse<Trulic.Runtime.TrulicRounding>(
                    rounded.RoundingMode, ignoreCase: false, out var mode)
                || !Enum.IsDefined(mode))
            {
                throw new InterpreterUnknownException(
                    $"rounding mode `{rounded.RoundingMode}`");
            }

            var operand = Eval(rounded.Operand, env);
            return rounded.Increment is { } increment
                ? ToRational(operand).Round(ToRational(Eval(increment, env)), mode)
                : Trulic.Runtime.TrulicMath.Round(ToRational(operand), rounded.DecimalPlaces, mode);
        }

        private object EvalUnary(UnaryExpr u, Dictionary<string, object> env)
        {
            if (ExpressionTypes.AsNumericLiteral(u) is { } literal
                && _analysis?.Typed.TypeOf(u)?.Type is { } type && _analysis.BaseTypeName(type) == "Decimal")
                return ExactRepresentation(Trulic.Runtime.Rational.ParseExact("-" + literal.RawValue), asDecimal: true);
            var v = Eval(u.Operand, env);
            return u.Operator switch
            {
                "-" => Neg(v),
                "!" or "not" => v is bool bb ? !bb : throw new InterpreterUnknownException("non-bool !"),
                _ => throw new InterpreterUnknownException($"unary `{u.Operator}`"),
            };
        }

        private object ReadName(AstNode node, string name, Dictionary<string, object> env)
        {
            if (_predicateSubject is { } subject && subject.Bindings.Contains(node))
            {
                return Member(subject.Result, name)
                    ?? (name == "Value" && subject.AliasResult
                        ? subject.Result
                        : throw new InterpreterUnknownException($"member `{name}` of the predicate result"));
            }
            return env.TryGetValue(name, out var value)
                ? value
                : throw new InterpreterUnknownException($"unbound `{name}`");
        }

        private object EvalQualifiedPath(QualifiedIdentifierExpr path, Dictionary<string, object> env, int partCount)
        {
            var current = ReadName(path, path.Parts[0], env);
            for (var i = 1; i < partCount; i++)
            {
                if (_readsAliasValue?.Invoke(path, i) == true)
                    continue;
                current = Member(current, path.Parts[i])
                    ?? throw new InterpreterUnknownException($"member `{path.Parts[i]}` of `{path.Parts[0]}`");
            }
            return current;
        }

        private object EvalMemberCallReceiver(CallExpr call, Dictionary<string, object> env) => call.Target switch
        {
            MemberAccessExpr access => Eval(access.Object, env),
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => EvalQualifiedPath(path, env, path.Parts.Count - 1),
            _ => throw new InterpreterUnknownException("call target has no receiver"),
        };

        private object EvalCall(CallExpr call, Dictionary<string, object> env)
        {
            var intrinsicName = call.Target switch
            {
                MemberAccessExpr access => access.MemberName,
                QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[^1],
                _ => null,
            };
            if (call.Arguments.Count == 0 && intrinsicName is "toDecimalExact" or "toIntegerExact")
            {
                return ExactRepresentation(ToRational(EvalMemberCallReceiver(call, env)), intrinsicName == "toDecimalExact");
            }
            if (call.Arguments.Count == 1 && intrinsicName is "mod" or "rem")
            {
                var left = EvalMemberCallReceiver(call, env);
                var right = Eval(call.Arguments[0], env);
                if (left is not BigInteger bl || right is not BigInteger br)
                    throw new InterpreterUnknownException($"non-integer `{intrinsicName}` operand");
                if (br.IsZero)
                    throw new DefectException(DefectKind.DivisionByZero, "divisor is zero");
                if (bl < long.MinValue || bl > long.MaxValue || br < long.MinValue || br > long.MaxValue)
                    throw new InterpreterUnknownException($"`{intrinsicName}` operand out of Integer range");
                return new BigInteger(intrinsicName == "mod"
                    ? Trulic.Runtime.TrulicMath.ModInteger((long)bl, (long)br)
                    : Trulic.Runtime.TrulicMath.RemInteger((long)bl, (long)br));
            }

            if (call.Target is MemberAccessExpr { MemberName: "sort" } member)
                return EvalSort(member.Object, call.Arguments, env);
            if (call.Target is MemberAccessExpr stringMember
                && TryEvalStringMember(stringMember, call.Arguments, env, out var stringResult))
                return stringResult;
            if (_directVerify && call.Target is MemberAccessExpr directMember
                && TryEvalDirectIntrinsic(directMember, call.Arguments, env, out var directResult))
                return directResult;
            if (_directVerify && call.Target is QualifiedIdentifierExpr { Parts: [.., "List", "Repeat"] }
                && call.Arguments.Count == 2)
                return EvalDirectListRepeat(call.Arguments, env);
            var foreign = _analysis?.ForeignCheckOwner(call);
            if (_analysis is not null && call.Arguments.Count == 1 && _analysis.AliasCall(call.Target) is { } aliasCall
                && (foreign is null || _analysis.NamesAliasIn(call.Target, aliasCall.AliasType, foreign)))
                return Eval(call.Arguments[0], env);
            if (_directCalls is not null)
                return _directCalls.Evaluate(this, _frames.LastOrDefault(frame => frame is not null) ?? _enclosing, call, env, foreign);
            if (_equivalenceCalls is not null)
                return _equivalenceCalls.Evaluate(this, _frames.LastOrDefault() ?? _enclosing, call, env, foreign);
            var name = call.Target switch
            {
                IdentifierExpr i => i.Name,
                QualifiedIdentifierExpr q => q.Parts[^1],
                _ => throw new InterpreterUnknownException("call target not name"),
            };
            if (!_functionsByName.TryGetValue(name, out var callee))
            {
                throw new InterpreterUnknownException($"call to `{name}` not in module");
            }
            if (foreign is not null && !foreign.Declarations.Any(d => ReferenceEquals(d, callee)))
            {
                throw new InterpreterUnknownException(
                    $"call to `{name}` in a check of `{foreign.Name}`: no function this module reads by that name is that module's");
            }
            if (callee.Body is null)
            {
                throw new InterpreterUnknownException($"`{name}` has no body");
            }
            if (callee.Params.Count != call.Arguments.Count)
            {
                throw new InterpreterUnknownException(
                    $"call to `{name}` has {call.Arguments.Count} arg(s); expected {callee.Params.Count}");
            }
            var callEnv = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < callee.Params.Count; i++)
            {
                callEnv[callee.Params[i].Name] = Eval(call.Arguments[i], env);
            }
            foreach (var capability in callee.Capabilities)
            {
                if (env.TryGetValue(capability, out var value)) callEnv[capability] = value;
            }
            Enter(callee);
            try
            {
                RequireChecksPass(callee, callEnv, this);
                MarkBodyEntered();
                return EvalBlock(callee.Body, callEnv);
            }
            finally
            {
                Leave();
            }
        }

        private bool TryEvalStringMember(MemberAccessExpr member, IReadOnlyList<AstNode> arguments,
            Dictionary<string, object> env, out object result)
        {
            result = false;
            if (arguments.Count != 1 || Eval(member.Object, env) is not string text
                || Eval(arguments[0], env) is not string value)
                return false;
            result = member.MemberName switch
            {
                "contains" => text.Contains(value, StringComparison.Ordinal),
                "startsWith" => Trulic.Runtime.TrulicString.StartsWith(text, value),
                "endsWith" => Trulic.Runtime.TrulicString.EndsWith(text, value),
                _ => result,
            };
            return member.MemberName is "contains" or "startsWith" or "endsWith";
        }

        private List<object> EvalSort(
            AstNode receiver,
            IReadOnlyList<AstNode> arguments,
            Dictionary<string, object> env)
        {
            if (arguments.Count is < 1 or > 2 || arguments[0] is not LambdaExpr selector)
                throw new InterpreterUnknownException("unsupported `sort` form");
            if (Eval(receiver, env) is not IEnumerable<object> values)
                throw new InterpreterUnknownException("`sort` receiver is not a list");

            string Select(object value)
            {
                var local = new Dictionary<string, object>(env, StringComparer.Ordinal)
                {
                    [selector.Parameter] = value,
                };
                EnterLambda();
                try
                {
                    return Eval(selector.Body, local) as string
                        ?? throw new InterpreterUnknownException("`sort` selector does not return text");
                }
                finally
                {
                    Leave();
                }
            }

            var collation = arguments.Count == 1
                ? Runtime.Collation.Ordinal
                : Eval(arguments[1], env) as Runtime.Collation
                    ?? throw new InterpreterUnknownException("`sort` collation is unavailable");
            return Trulic.Runtime.TrulicSort.TrulicSortBy(values, Select, collation).ToList();
        }

        public static void RequireChecksPass(
            FunctionDecl fn, Dictionary<string, object> callEnv, Interpreter interp)
        {
            foreach (var check in fn.Checks)
            {
                var v = interp.EvalCondition(check.Condition, callEnv, BranchSiteKind.Check);
                if (v is not bool vb)
                {
                    throw new InterpreterUnknownException(
                        $"check precondition on `{fn.Name}` did not evaluate to a boolean");
                }
                if (!vb) throw new SampleRejectedException(fn, check, callEnv);
            }
        }

        [SuppressMessage("Performance", "CA1859",
            Justification = "Integer and Rational operands have distinct exact runtime representations.")]
        private static object Add(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba + bb);
            if (a is string sa && b is string sb) return sa + sb;
            return ToRational(a) + ToRational(b);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Integer and Rational operands have distinct exact runtime representations.")]
        private static object Sub(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba - bb);
            return ToRational(a) - ToRational(b);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Integer and Rational operands have distinct exact runtime representations.")]
        private static object Mul(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba * bb);
            return ToRational(a) * ToRational(b);
        }
        private static Trulic.Runtime.Rational Div(object a, object b)
        {
            var divisor = ToRational(b);
            if (divisor.Numerator.IsZero) throw new DefectException(DefectKind.DivisionByZero, "divisor is zero");
            return ToRational(a) / divisor;
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Integer and Rational operands have distinct exact runtime representations.")]
        private static object Neg(object v)
        {
            if (v is BigInteger bi) return GuardOverflow(-bi);
            if (v is Trulic.Runtime.Rational rational) return -rational;
            if (v is decimal d) return -Trulic.Runtime.Rational.FromDecimal(d);
            throw new InterpreterUnknownException($"cannot negate {v.GetType().Name}");
        }

        private static BigInteger GuardOverflow(BigInteger result)
        {
            if (result < long.MinValue || result > long.MaxValue)
            {
                throw new DefectException(DefectKind.ArithmeticOverflow,
                    $"result {result} exceeds the Integer range");
            }
            return result;
        }
    }
}

internal sealed class InterpreterUnknownException : Exception
{
    public InterpreterUnknownException(string message) : base(message) { }
}

internal sealed class DefectException : Exception
{
    public DefectException(DefectKind kind, string detail)
        : base(detail) => Kind = kind;

    public DefectKind Kind { get; }
}

internal class SampleRejectedException : Exception
{
    public SampleRejectedException(
        FunctionDecl owner, CheckClause check, IReadOnlyDictionary<string, object> arguments,
        string message = "sample rejected by check precondition")
        : base(message)
    {
        Owner = owner;
        Check = check;
        Arguments = arguments;
    }

    public FunctionDecl Owner { get; }

    public CheckClause Check { get; }

    public IReadOnlyDictionary<string, object> Arguments { get; }
}

internal sealed class LandingRejectedException : SampleRejectedException
{
    public LandingRejectedException(
        FunctionDecl owner, CheckedType type, CheckClause check, IReadOnlyDictionary<string, object> arguments)
        : base(owner, check, arguments, $"sample rejected by a landing at {type.Name}")
    {
        Type = type;
    }

    public CheckedType Type { get; }
}

internal sealed class LandingThrewException : Exception
{
    public LandingThrewException(
        CheckedType type, CheckClause check, object value, AstNode? site = null, bool inEnclosingBody = false)
        : base($"`{ConjectureSampler.Show(value)}` lands as a {type.Name} and fails `{TrulicExpressionFormatter.Format(check.Condition)}`, "
            + "and the function does not carry that rejection, so the host throws")
    {
        Type = type;
        Check = check;
        Site = site;
        InEnclosingBody = inEnclosingBody;
    }

    public CheckedType Type { get; }

    public CheckClause Check { get; }

    public AstNode? Site { get; }

    public bool InEnclosingBody { get; }
}
