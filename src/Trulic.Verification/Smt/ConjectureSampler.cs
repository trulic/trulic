using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Randomised-sampling discharge for <c>conjecture</c> blocks. A conjecture
/// is never labelled "proven"; this sampler reports either a counter-example
/// (state <c>failed</c>) or "sampled N cases" with the seed for
/// reproducibility (state <c>verified</c> only in the conjecture-specific
/// sense — the unified outcome stays <c>verified</c> but the entry name
/// keeps the conjecture distinction so reporting can call it out).
///
/// <para>Day-one generator set, aligned with ADR-0002:</para>
/// <list type="bullet">
///   <item><c>Integer</c> — boundary values plus uniform random in
///   <c>[-1024, 1024]</c>.</item>
///   <item><c>Decimal</c> — boundary values plus random fractions with
///   small denominators; exact under string serialisation.</item>
///   <item><c>Boolean</c> — both values.</item>
///   <item><c>String</c> — refused per #279.</item>
///   <item>Other types — refused; the entry reports the missing generator.</item>
///   <item><c>extern</c> functions — refused regardless of domain; the
///   interpreter cannot evaluate a host body, and sampling against the
///   bundled implementation is not yet supported. The message points at
///   <c>verify</c> vectors instead.</item>
/// </list>
///
/// <para>The interpreter walks the same AST as the SMT encoder; it inlines
/// in-module function calls, evaluates arithmetic over <see cref="decimal"/>
/// for both <c>Integer</c> and <c>Decimal</c> sources, and short-circuits
/// boolean operators. Constructs it cannot evaluate trigger an Unverified
/// result rather than a crash.</para>
/// </summary>
public sealed class ConjectureSampler
{
    public const int DefaultCaseCount = 200;


    public enum Outcome
    {
        Verified,   // No counter-example in any sample; reports evaluated case count and seed
        Failed,     // A sample produced a counter-example
        Unverified, // Interpreter could not evaluate (out-of-scope construct)
        Refused,    // Sampler declined: unsupported domain (raw String, unresolvable/unknown type), an extern or bodyless target, or no sample reached the assertions (vacuous `where`, or a caseCount that drew none)
    }

    public readonly record struct Result(
        Outcome Outcome,
        string Detail,
        ulong Seed,
        int CasesRun);

    public static Result Sample(
        ConjectureBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ulong seed,
        int caseCount = DefaultCaseCount)
        => Sample(conjecture, enclosingFunction, module, ModuleAnalysis.Build(module), seed, caseCount);

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups so the
    /// dispatcher amortises dictionary construction across every conjecture
    /// in the same module.
    /// </summary>
    internal static Result Sample(
        ConjectureBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ulong seed,
        int caseCount = DefaultCaseCount)
    {
        ArgumentNullException.ThrowIfNull(conjecture);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        // The seam is TOTAL: a conjecture always produces a row, because the
        // sampler's own escape took a whole run down at exit 255 with no table
        // (#979). The argument checks above stay outside it — a null argument
        // is the caller's defect, not a sample's.
        return RunGuarded(
            seed, () => SampleCore(conjecture, enclosingFunction, module, analysis, seed, caseCount));
    }

    /// <summary>
    /// The whole-call backstop. Everything it wraps outside the case loop —
    /// binding-type resolution, inherited alias checks, the width map — reads
    /// the DECLARATIONS and evaluates nothing of the author's program, so an
    /// exception here is a fault of the sampler and never a counter-example.
    /// The row is therefore <c>Unverified</c> unconditionally, with no case
    /// counted: a <c>Failed</c> naming a defect no sample reached is the wrong
    /// answer this change exists to remove, arriving from the other side.
    /// <para>The exception TYPE is carried because the message alone leaves an
    /// internal fault unattributable.</para>
    /// </summary>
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
                seed, 0);
        }
    }

    /// <summary>
    /// The ADR-0009 defect an exception raised by a SAMPLE denotes, or
    /// <c>null</c> where it denotes none. A sample that reaches a defect is a
    /// counter-example; a sample that raises anything else is a limit of this
    /// interpreter rather than a verdict about the claim.
    /// <para>
    /// Two questions, answered in that order. The interpreter raises
    /// <see cref="DefectException"/> at every defect site it owns —
    /// <c>GuardOverflow</c>, <c>GuardDecimal</c>, <c>Div</c> — and that signal
    /// carries the kind the SITE chose, which is the answer whenever there is
    /// one. <see cref="RuntimeDefects.KindOf"/> answers for what no site
    /// claimed, and it is a backstop rather than the classification:
    /// <c>ConjectureSamplerTests</c> holds the line that every site raises
    /// its own signal, so the day the backstop starts deciding a real verdict
    /// that test goes red first.
    /// </para>
    /// <para>
    /// Only the per-case catch may ask this. Before a sample is drawn, nothing
    /// of the author's program has run, so no exception there can be a defect
    /// OF THE PROGRAM — <see cref="RunGuarded"/> answers <c>Unverified</c>
    /// without asking.
    /// </para>
    /// </summary>
    internal static DefectKind? DefectOf(Exception escaped) => escaped switch
    {
        DefectException defect => defect.Kind,
        _ => RuntimeDefects.KindOf(escaped),
    };

    /// <summary>
    /// The verdict for an exception that escaped a sample's evaluation, and the
    /// one place that decides it. A defect is a <c>Failed</c> row naming the
    /// defect; every other exception is an <c>Unverified</c> row carrying the
    /// exception's message. Neither leaves the run.
    /// <para><paramref name="counted"/> says whether this sample already
    /// reached <paramref name="casesRun"/>; a counter-example reports the count
    /// including itself, as the <c>!holds</c> path does.</para>
    /// </summary>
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
            // The type and the witness ride along because an unexpected
            // exception is diagnosed from them: the message alone is host text
            // this language promises nothing about, and the assignment is the
            // only input the reader can re-run.
            : new Result(Outcome.Unverified,
                $"interpreter could not evaluate {site}: "
                + $"{escaped.GetType().Name}: {escaped.Message}{witness}",
                seed, casesRun);
    }

    private static Result SampleCore(
        ConjectureBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ulong seed,
        int caseCount)
    {
        // An extern has no Trulic body the interpreter can evaluate, and
        // sampling against the bundled C# implementation is not supported
        // yet. Refuse up front (a widenable "can't-yet") with an actionable
        // message, instead of degrading to Unverified with a confusing
        // "function has no body" once the sampler reaches the implicit call.
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
        {
            return new Result(Outcome.Refused,
                $"conjecture on extern `{enclosingFunction.Name}` requires sampling against the bundled implementation, " +
                "which is not yet supported; use `verify` with explicit known-answer vectors",
                seed, 0);
        }

        var functionsByName = analysis.FunctionsByName;

        // Resolve each binding's effective type. Raw String is refused
        // per the day-one generator scope. A refined alias contributes its
        // inherited `check` clauses (#458b): samples are drawn from the base
        // sort, so values the alias excludes must be filtered out or they
        // surface as impossible counter-examples.
        var bindings = new List<(string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks)>();
        foreach (var b in conjecture.Bindings)
        {
            var typeRef = b.Type ?? enclosingFunction.Params
                .FirstOrDefault(p => p.Name == b.Name)?.Type;
            if (typeRef is null)
            {
                return new Result(Outcome.Refused,
                    $"binding `{b.Name}` has no resolvable type", seed, 0);
            }
            // Resolve through the alias chain across every module in scope so a
            // binding typed as a multi-hop alias, or an alias imported from a
            // sibling module (`type Rate: Decimal` in another module), collapses
            // to its primitive base — otherwise it is spuriously refused as a
            // type "for which no generator exists yet".
            var baseName = analysis.ResolveBaseTypeName(typeRef.Name);
            if (baseName == "String")
            {
                return new Result(Outcome.Refused,
                    $"binding `{b.Name}` is `String`; raw String is not in the day-one generator set (#279)",
                    seed, 0);
            }
            if (baseName is not ("Integer" or "Int32" or "Int64" or "Decimal" or "Boolean"))
            {
                return new Result(Outcome.Refused,
                    $"binding `{b.Name}` is of type `{typeRef.Name}` for which no generator exists yet",
                    seed, 0);
            }
            bindings.Add((b.Name, baseName, analysis.CollectInheritedChecks(typeRef.Name)));
        }

        // XOR-fold the 64-bit seed before casting to int so the upper
        // 32 bits aren't silently dropped. Two seeds that share the
        // lower 32 bits (e.g. derived from "X" / "Y" hashing to similar
        // truncations) would otherwise produce identical sample streams
        // and the seed-reproducibility contract would be observable
        // only up to half its bits.
        var rng = new Random(unchecked((int)(seed ^ (seed >> 32))));
        var widthMap = SamplerWidthMap.Build(enclosingFunction, conjecture, bindings, functionsByName, analysis);
        var interpreter = new Interpreter(enclosingFunction, functionsByName, widthMap);

        var casesRun = 0;
        for (int caseIdx = 0; caseIdx < caseCount; caseIdx++)
        {
            // DRAWING the sample is the generator's work and not the author's
            // program, so it sits outside the classifying `try` below. An
            // exception here is a fault of this sampler; calling it a defect
            // would name a counter-example against a claim nothing evaluated.
            var assignment = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                for (int bindingIdx = 0; bindingIdx < bindings.Count; bindingIdx++)
                {
                    var (name, typeName, _) = bindings[bindingIdx];
                    assignment[name] = Draw(typeName, rng, caseIdx, bindingIdx, bindings.Count);
                }
            }
            catch (Exception generatorFault)
            {
                return new Result(Outcome.Unverified,
                    $"the generator could not draw case {caseIdx}: "
                    + $"{generatorFault.GetType().Name}: {generatorFault.Message}",
                    seed, casesRun);
            }

            var counted = false;
            try
            {
                // Evaluating the DOMAIN FILTER (refined-alias checks + `where`).
                // A defect raised here is a defect of the CLAIM: the filter is
                // part of what the claim states, so a sample on which its own
                // domain predicate throws is one the emitted code cannot
                // evaluate either. Reporting it as a counter-example is what
                // keeps this tier's answer next to the proof tier's, which
                // records the filter's arithmetic as an obligation like any
                // other and refuses. Skipping it hid the disagreement instead:
                // `where a * a >= 0.0` discarded every overflowing draw and
                // reported Verified beside a Refused proof.
                //
                // A filter that merely evaluates FALSE still filters, and so
                // does a `check … rejects` precondition — a rejection is a
                // domain outcome, never a defect (ADR-0009).
                try
                {
                    // #458(b) — a sampled value the binding's refined-alias
                    // constraints exclude is not a legal inhabitant of the type;
                    // skip it exactly like a failed `where` filter.
                    if (!SatisfiesAliasChecks(bindings, assignment, interpreter)) continue;

                    // Where clause acts as a filter: skip samples that don't
                    // satisfy it. Report only samples that actually reach the
                    // assertions so vacuous filters cannot masquerade as coverage.
                    if (conjecture.Where is not null)
                    {
                        var w = interpreter.Eval(conjecture.Where, assignment);
                        if (w is not bool wb || !wb) continue;
                    }
                }
                catch (Exception filterEscape) when (DefectOf(filterEscape) is not null)
                {
                    return EscapedSample(
                        filterEscape, seed, casesRun, counted: false,
                        $"at case {caseIdx}, in the claim's domain filter",
                        "; " + FormatAssignment(assignment));
                }

                casesRun++;
                counted = true;
                // Rows are independent claims: a row whose invocation rejects
                // this sample (#499 — a check precondition, the enclosing
                // function's or an inlined callee's) is vacuous for it, but
                // the remaining rows must still be evaluated — skipping the
                // whole sample would let one row's precondition mask another
                // row's counter-example. A sample counts only if at least one
                // row actually evaluated.
                var anyRowEvaluated = false;
                foreach (var assertion in conjecture.Assertions)
                {
                    bool holds;
                    try
                    {
                        holds = EvaluateAssertion(assertion, enclosingFunction, assignment, interpreter);
                    }
                    catch (SampleRejectedException)
                    {
                        continue;
                    }
                    anyRowEvaluated = true;
                    if (!holds)
                    {
                        return new Result(Outcome.Failed,
                            $"counter-example at case {caseIdx}: " + FormatAssignment(assignment),
                            seed, casesRun);
                    }
                }
                if (!anyRowEvaluated)
                {
                    casesRun--;
                    continue;
                }
            }
            catch (SampleRejectedException)
            {
                // A rejection raised outside the row loop — from the `where`
                // clause's own function calls — filters the whole sample,
                // exactly like a false `where`.
                if (counted) casesRun--;
                continue;
            }
            catch (Exception escaped)
            {
                // ADR-0009: a sampled input that reaches a defect (overflow,
                // divide by zero, out-of-bounds indexing) is a concrete
                // counter-example, because the generated code throws for it.
                // Anything else the sample raises is this interpreter's limit.
                // One owner decides which, and it decides for every exception.
                return EscapedSample(
                    escaped, seed, casesRun, counted,
                    $"at case {caseIdx}", "; " + FormatAssignment(assignment));
            }
        }

        if (casesRun == 0)
        {
            // No sample reached the assertions, so nothing was actually
            // checked — Verified would be vacuous. Report the real cause: a
            // `where` clause, `check` preconditions, and/or refined-alias
            // constraints that rejected every attempt, or a degenerate
            // caseCount that drew no samples at all.
            var hasFilter = conjecture.Where is not null
                || enclosingFunction.Checks.Count > 0
                || bindings.Exists(b => b.AliasChecks.Count > 0);
            var cause = hasFilter
                ? $"where clause / check constraints rejected all {caseCount} attempted samples"
                : $"no samples were drawn (caseCount = {caseCount})";
            return new Result(Outcome.Refused,
                $"{cause}, seed 0x{seed:X8}; no assertions were evaluated",
                seed, 0);
        }

        return new Result(Outcome.Verified,
            $"sampled {casesRun} cases, seed 0x{seed:X8}, no counter-example",
            seed, casesRun);
    }

    // Evaluate each binding's inherited alias `check` clauses (expressed
    // against `value`) for the drawn sample. False → the sample is not a
    // legal inhabitant of the refined type. A clause the interpreter cannot
    // evaluate surfaces as InterpreterUnknownException → Unverified, matching
    // the encoder's failure mode for the same construct.
    private static bool SatisfiesAliasChecks(
        List<(string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks)> bindings,
        Dictionary<string, object> assignment,
        Interpreter interp)
    {
        foreach (var (name, _, aliasChecks) in bindings)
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
        Dictionary<string, object> binding,
        Interpreter interp)
    {
        // Build the implicit call site: bind each parameter to the
        // corresponding tuple input expression's evaluated value.
        if (assertion.Inputs.Count != fn.Params.Count)
        {
            throw new InterpreterUnknownException(
                $"assertion tuple has {assertion.Inputs.Count} input(s) but function expects {fn.Params.Count}");
        }

        // Tuple inputs evaluate in the conjecture's `binding` env (so a
        // bare name like `n` resolves to its sampled value), but the
        // enclosing function's body is inlined in a FRESH env containing
        // only its own parameters — the function body must not see the
        // conjecture's forall bindings or unrelated names from the caller.
        var callEnv = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int i = 0; i < fn.Params.Count; i++)
        {
            callEnv[fn.Params[i].Name] = interp.Eval(assertion.Inputs[i], binding);
        }

        // #499 — the function only returns for inputs its `check … rejects`
        // preconditions accept; a rejected input can never witness a
        // counter-example against the returned value.
        Interpreter.RequireChecksPass(fn, callEnv, interp);

        var lhs = interp.EvalBlock(fn.Body ?? throw new InterpreterUnknownException(
            $"function `{fn.Name}` has no body"), callEnv);

        if (assertion.Expected.EqualityValue is null)
        {
            throw new InterpreterUnknownException("non-equality / non-comparison expectations are out of scope for conjecture day-one");
        }

        var rhs = interp.Eval(assertion.Expected.EqualityValue, binding);
        return Compare(lhs, rhs, assertion.Expected.ComparisonOp);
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
        return ValueCompare(a, b) == 0;
    }

    private static int ValueCompare(object a, object b)
    {
        // `Integer` values are unbounded BigInteger (matching the proof tier's
        // unbounded-ℤ model, #358). Compare them in their own domain — a product
        // like n*n can exceed the Decimal range, so routing through ToDecimal
        // would overflow.
        if (a is BigInteger ba && b is BigInteger bb) return ba.CompareTo(bb);
        return ToDecimal(a).CompareTo(ToDecimal(b));
    }

    private static decimal ToDecimal(object v) => v switch
    {
        BigInteger bi => BigIntegerToDecimal(bi),
        long l => l,
        decimal d => d,
        int i => i,
        bool bb => bb ? 1 : 0,
        // Defensive `?.` so the diagnostic survives an unexpected null
        // rather than masking the real defect behind an NRE — Trulic
        // proof bodies don't produce `null`, but the interpreter's
        // error path should still describe what it actually got.
        _ => throw new InterpreterUnknownException($"cannot compare value of type {v?.GetType().Name ?? "null"}"),
    };

    // A value only reaches Decimal when an Integer crosses into decimal/division
    // territory. An unbounded BigInteger can exceed the Decimal range; treat that
    // as outside the verifiable domain (the outer loop maps it to Unverified)
    // rather than letting an OverflowException escape the interpreter.
    private static decimal BigIntegerToDecimal(BigInteger value)
    {
        try { return (decimal)value; }
        catch (OverflowException) { throw new InterpreterUnknownException($"value {value} is outside the Decimal range"); }
    }

    private static (BigInteger Min, BigInteger Max) WidthBounds(SmtExprEncoder.IntWidth width) =>
        width == SmtExprEncoder.IntWidth.Bits32
            ? (int.MinValue, int.MaxValue)
            // Unset (a conjecture with no integer binding, or a mixed-width one)
            // resolves to the 64-bit Integer default.
            : ((BigInteger)long.MinValue, long.MaxValue);

    private static string WidthName(SmtExprEncoder.IntWidth width) =>
        width == SmtExprEncoder.IntWidth.Bits32 ? "Int32" : "Int64";

    /// <summary>
    /// The runtime range each numeric type occupies, and the two magnitudes a
    /// generator needs beside its ends. ONE table for every numeric type: the
    /// boundary set below is DERIVED from it rather than listed beside it, so a
    /// type added here cannot be silently clamped the way <c>Decimal</c> was.
    /// </summary>
    /// <param name="One">The unit step — the smallest whole magnitude.</param>
    /// <param name="Smallest">The smallest magnitude the type can hold at all.
    /// Equal to <paramref name="One"/> for a whole-number type; for a
    /// <c>Decimal</c> it is one unit at scale 28, where the type loses
    /// information rather than throwing (language reference §3.1.4).</param>
    private readonly record struct NumericDomain(
        decimal Min, decimal Max, decimal One, decimal Smallest);

    private static NumericDomain? DomainOf(string typeName) => typeName switch
    {
        "Integer" or "Int64" => new NumericDomain(long.MinValue, long.MaxValue, 1m, 1m),
        "Int32" => new NumericDomain(int.MinValue, int.MaxValue, 1m, 1m),
        // The range is the CONTRACT's (#910), not the host's: §3.1.4 states the
        // magnitude a `Decimal` holds, and the generator samples that statement.
        "Decimal" => new NumericDomain(
            -SmtTypeMapping.DecimalCoefficientBound,
            SmtTypeMapping.DecimalCoefficientBound,
            1m,
            SmallestDecimal),
        _ => null,
    };

    /// <summary>The smallest magnitude a <c>Decimal</c> can hold: one unit at
    /// scale 28.</summary>
    private const decimal SmallestDecimal = 0.0000000000000000000000000001m;

    /// <summary>
    /// The deterministic boundary values a type's generator draws before it
    /// drifts into uniform random territory. Empty for a type whose whole
    /// domain is the random branch.
    /// <para>
    /// The extremes are the FULL runtime range of the type (ADR-0009). The
    /// earlier half-max clamps were engineered so even doubling a sample could
    /// not overflow, which made the overflow defect UNWITNESSABLE: the tier
    /// that exists to find a counter-example could not draw one. Every numeric
    /// row therefore carries its type's MIN and MAX, and a magnitude whose
    /// SQUARE leaves the range, so a two-operand body — the shape a rule author
    /// actually writes — reaches the trap without needing eleven factors.
    /// </para>
    /// <para>
    /// The last pair is the SMALLEST magnitude, which is a boundary for a
    /// different reason: it is where a <c>Decimal</c> rounds rather than
    /// throwing, so a claim false only near the scale limit is drawn rather
    /// than missed. For a whole-number type it coincides with the unit and the
    /// set is one pair shorter.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<object> BoundariesFor(string typeName)
    {
        if (Boundaries.TryGetValue(typeName, out var cached)) return cached;
        return System.Array.Empty<object>();
    }

    /// <summary>Every type name the generator answers for. The boundary sets and
    /// the random branch both read it, so a name in one and not the other is a
    /// gap <c>SamplerBoundaryTests</c> reddens on.</summary>
    internal static readonly IReadOnlyList<string> GeneratedTypeNames =
        ["Integer", "Int64", "Int32", "Decimal", "Boolean"];

    private static readonly Dictionary<string, IReadOnlyList<object>> Boundaries =
        BuildBoundaries();

    private static Dictionary<string, IReadOnlyList<object>> BuildBoundaries()
    {
        var built = new Dictionary<string, IReadOnlyList<object>>(StringComparer.Ordinal);
        foreach (var name in GeneratedTypeNames)
        {
            if (DomainOf(name) is not { } domain) continue;
            built[name] = Derive(domain, name == "Decimal");
        }
        return built;
    }

    private static List<object> Derive(NumericDomain domain, bool fractional)
    {
        var magnitudes = new List<decimal>
        {
            0m, domain.One, -domain.One,
            domain.Max, domain.Min,
            RootBelow(domain.Max), -RootBelow(domain.Max),
        };
        if (fractional)
        {
            magnitudes.AddRange([0.5m, -0.5m, domain.Smallest, -domain.Smallest]);
        }
        return magnitudes
            .Select(m => fractional ? m : (object)(BigInteger)m)
            .ToList();
    }

    /// <summary>The largest power of ten whose SQUARE leaves the range. Derived
    /// so every numeric type gets the magnitude that makes a two-operand
    /// product overflow, instead of one type getting a hand-picked literal.</summary>
    private static decimal RootBelow(decimal max)
    {
        // `magnitude > max / magnitude` rather than `magnitude * magnitude > max`:
        // the square is the value that must LEAVE the range, so computing it
        // here would throw the very defect this magnitude exists to provoke.
        var magnitude = 1m;
        while (magnitude <= max / magnitude) magnitude *= 10m;
        return magnitude;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    internal static object Draw(
        string typeName, Random rng, int caseIdx, int bindingIdx, int bindingCount)
    {
        var boundaries = BoundariesFor(typeName);
        if (BoundaryIndex(caseIdx, bindingIdx, bindingCount, boundaries.Count) is { } boundaryIdx)
        {
            return boundaries[boundaryIdx];
        }

        return typeName switch
        {
            "Integer" or "Int64" or "Int32" => (BigInteger)(rng.Next(-1024, 1025)),
            "Decimal" => RandomDecimal(rng),
            "Boolean" => rng.Next(0, 2) == 0,
            _ => throw new InvalidOperationException($"no generator for {typeName}"),
        };
    }

    /// <summary>
    /// Which boundary a binding takes at a case, or null once the boundary
    /// phase is over and the draw is uniform random.
    /// <para>
    /// Boundary-first, so a failure is found deterministically before the
    /// random draws start. Case 0 is an all-zero smoke case across every
    /// binding. After it the cases walk the non-zero boundaries in SWEEPS, and
    /// the sweep number is the offset between neighbouring bindings: sweep 0
    /// moves every binding in LOCKSTEP, so two bindings hold the same extreme
    /// at once; sweep 1 offsets the second binding by one; and after
    /// <c>Count - 1</c> sweeps every ordered pair of non-zero boundaries has
    /// been drawn.
    /// </para>
    /// <para>
    /// The lockstep sweep is the one this generator was missing, and the shape
    /// it costs is the common one: a fixed offset can never put two bindings on
    /// two same-sign extremes, so <c>a + b</c> over two bindings drew
    /// <c>(Max, Min)</c> and never <c>(Max, Max)</c>, reported Verified, and
    /// disagreed with a Refused proof. A single binding needs no sweeps and
    /// takes one pass, which is the stream it had.
    /// </para>
    /// </summary>
    internal static int? BoundaryIndex(int caseIdx, int bindingIdx, int bindingCount, int count)
    {
        if (count <= 0 || caseIdx < 0) return null;
        if (caseIdx == 0) return 0;

        var nonZero = count - 1;
        var sweeps = bindingCount <= 1 ? 1 : nonZero;
        if (caseIdx > nonZero * sweeps) return null;

        var step = caseIdx - 1;
        var sweep = step / nonZero;
        var position = step % nonZero;
        return ((position + (bindingIdx * sweep)) % nonZero) + 1;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    private static decimal RandomDecimal(Random rng)
    {
        // Build a fraction with a small denominator so the value is exactly
        // representable as a Decimal (avoids the precision-mismatch class
        // of false failures conjecture must not surface).
        var numerator = rng.Next(-1024, 1025);
        var denom = rng.Next(1, 17);
        return (decimal)numerator / denom;
    }

    private static string FormatAssignment(Dictionary<string, object> a) =>
        string.Join(", ", a.Select(kv => $"{kv.Key} = {kv.Value}"));

    /// <summary>
    /// Tiny tree-walking interpreter — covers the same expression surface as
    /// the SMT encoder, but produces concrete CLR values instead of Z3
    /// formulas.
    /// </summary>
    private sealed class Interpreter
    {
        private readonly FunctionDecl _enclosing;
        private readonly IReadOnlyDictionary<string, FunctionDecl> _functionsByName;
        // Per-operation runtime width (ADR-0009): each integer `+ - *` (and
        // unary `-`) node is range-checked against ITS OWN operands' width, so
        // a mixed-width signature or an aliased Int32 never widens an operation
        // and hides its overflow.
        private readonly SamplerWidthMap _widthMap;

        public Interpreter(
            FunctionDecl enclosing,
            IReadOnlyDictionary<string, FunctionDecl> functionsByName,
            SamplerWidthMap widthMap)
        {
            _enclosing = enclosing;
            _functionsByName = functionsByName;
            _widthMap = widthMap;
        }

        public object Eval(AstNode node, Dictionary<string, object> env)
        {
            switch (node)
            {
                case LiteralExpr lit:
                    return EvalLiteral(lit);
                case IdentifierExpr id:
                    if (!env.TryGetValue(id.Name, out var v))
                    {
                        throw new InterpreterUnknownException($"unbound `{id.Name}`");
                    }
                    return v;
                case BinaryExpr b:
                    return EvalBinary(b, env);
                case UnaryExpr u:
                    return EvalUnary(u, env);
                case IfExpr ife:
                    var c = Eval(ife.Condition, env);
                    if (c is not bool cb) throw new InterpreterUnknownException("if condition not bool");
                    return Eval(cb ? ife.ThenBranch : ife.ElseBranch, env);
                case CallExpr call:
                    return EvalCall(call, env);
                case ReturnStatement ret:
                    return Eval(ret.Value, env);
                default:
                    throw new InterpreterUnknownException($"expression form `{node.GetType().Name}`");
            }
        }

        public object EvalBlock(Block block, Dictionary<string, object> env)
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
                    case IfStatement ifs:
                        var c = Eval(ifs.Condition, local);
                        if (c is not bool cb) throw new InterpreterUnknownException("if condition not bool");
                        if (cb)
                        {
                            // Then-branch may early-return; reuse EvalBlock
                            // and propagate the value out of this block.
                            return EvalBlock(ifs.ThenBlock, local);
                        }
                        else if (ifs.ElseBlock is not null)
                        {
                            return EvalBlock(ifs.ElseBlock, local);
                        }
                        break;
                    default:
                        throw new InterpreterUnknownException($"statement `{stmt.GetType().Name}`");
                }
            }
            if (block.TrailingExpr is null)
            {
                throw new InterpreterUnknownException("block has no trailing value");
            }
            return Eval(block.TrailingExpr, local);
        }

        // A literal the host cannot read is a text this interpreter cannot
        // evaluate, never a defect: no operation ran. The seam reads the
        // exception TYPE, so the site that knows better says so here.
        private static object EvalLiteral(LiteralExpr lit)
        {
            try
            {
                return lit.Kind switch
                {
                    LiteralKind.Integer => (object)BigInteger.Parse(lit.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture),
                    LiteralKind.Decimal => decimal.Parse(lit.RawValue, NumberStyles.Float, CultureInfo.InvariantCulture),
                    LiteralKind.Boolean => lit.RawValue is "true",
                    _ => throw new InterpreterUnknownException($"literal kind {lit.Kind}"),
                };
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw new InterpreterUnknownException(
                    $"literal `{lit.RawValue}` is not a value of its type");
            }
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
                case "+": return Add(b, left, right);
                case "-": return Sub(b, left, right);
                case "*": return Mul(b, left, right);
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

        private object EvalUnary(UnaryExpr u, Dictionary<string, object> env)
        {
            var v = Eval(u.Operand, env);
            return u.Operator switch
            {
                "-" => Neg(u, v),
                "!" or "not" => v is bool bb ? !bb : throw new InterpreterUnknownException("non-bool !"),
                _ => throw new InterpreterUnknownException($"unary `{u.Operator}`"),
            };
        }

        private object EvalCall(CallExpr call, Dictionary<string, object> env)
        {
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
            if (callee.Body is null)
            {
                throw new InterpreterUnknownException($"`{name}` has no body");
            }
            if (callee.Params.Count != call.Arguments.Count)
            {
                // Defence against malformed AST or future syntax that lets a
                // call escape arity checking — throw a typed exception the
                // outer loop catches and surfaces as Unverified with a clear
                // detail, rather than letting the indexer below raise
                // IndexOutOfRangeException.
                throw new InterpreterUnknownException(
                    $"call to `{name}` has {call.Arguments.Count} arg(s); expected {callee.Params.Count}");
            }
            // Lexical scoping: the callee sees only its own parameters,
            // not the caller's locals or any conjecture-level bindings.
            // Arguments are still evaluated in the caller's `env`.
            var callEnv = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < callee.Params.Count; i++)
            {
                callEnv[callee.Params[i].Name] = Eval(call.Arguments[i], env);
            }
            // #499 — an inlined callee's preconditions gate its return the
            // same way the enclosing function's do: a rejected argument means
            // the whole evaluation rejects this sample.
            RequireChecksPass(callee, callEnv, this);
            return EvalBlock(callee.Body, callEnv);
        }

        /// <summary>
        /// Evaluate a function's `check … rejects` preconditions against a
        /// bound parameter environment. A check evaluating to <c>false</c>
        /// means the function rejects this input — the sample is skipped via
        /// <see cref="SampleRejectedException"/> (#499). A check the
        /// interpreter cannot evaluate surfaces as the usual
        /// <see cref="InterpreterUnknownException"/> → Unverified.
        /// </summary>
        public static void RequireChecksPass(
            FunctionDecl fn, Dictionary<string, object> callEnv, Interpreter interp)
        {
            foreach (var check in fn.Checks)
            {
                var v = interp.Eval(check.Condition, callEnv);
                if (v is not bool vb)
                {
                    throw new InterpreterUnknownException(
                        $"check precondition on `{fn.Name}` did not evaluate to a boolean");
                }
                if (!vb) throw new SampleRejectedException();
            }
        }

        // Integer arithmetic is computed in unbounded BigInteger but then
        // range-checked against the runtime width (ADR-0009): a result the
        // generated `checked` code would throw on is a reachable overflow
        // defect, reported as a Failed counter-example rather than silently
        // treated as a true mathematical property. Decimal operands stay decimal.
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Add(AstNode node, object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(node, ba + bb);
            return GuardDecimal(ToDecimal(a), ToDecimal(b), static (x, y) => x + y);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Sub(AstNode node, object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(node, ba - bb);
            return GuardDecimal(ToDecimal(a), ToDecimal(b), static (x, y) => x - y);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Mul(AstNode node, object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(node, ba * bb);
            return GuardDecimal(ToDecimal(a), ToDecimal(b), static (x, y) => x * y);
        }
        private static decimal Div(object a, object b)
        {
            // Exact division in Trulic always yields a Decimal regardless of
            // operand kinds (language reference §4.8.7: `5 / 2 == 2.5`, not `2`).
            // A zero divisor is a defect (ADR-0009): the generated code throws
            // DivideByZeroException, so the sampled input is a counter-example.
            var db = ToDecimal(b);
            if (db == 0) throw new DefectException(DefectKind.DivisionByZero, "divisor is zero");
            return GuardDecimal(ToDecimal(a), db, static (x, y) => x / y);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Neg(UnaryExpr node, object v)
        {
            if (v is BigInteger bi) return GuardOverflow(node, -bi);
            if (v is decimal d) return -d;  // negation of a representable Decimal is representable
            throw new InterpreterUnknownException($"cannot negate {v.GetType().Name}");
        }

        // A `Decimal` is `±c × 10⁻ˢ` with `c < 2⁹⁶`, and an operation whose exact
        // result leaves that range throws (#910). The generated code throws the
        // same way, so the sampled input is a counter-example rather than a
        // limit of this interpreter (ADR-0009).
        private static decimal GuardDecimal(decimal a, decimal b, Func<decimal, decimal, decimal> op)
        {
            try { return op(a, b); }
            catch (OverflowException)
            {
                throw new DefectException(DefectKind.ArithmeticOverflow,
                    "result exceeds the Decimal range");
            }
        }

        // Range-check an integer arithmetic result against the node's runtime
        // width (ADR-0009).
        private BigInteger GuardOverflow(AstNode node, BigInteger result)
        {
            var width = _widthMap.WidthOf(node);
            var (min, max) = WidthBounds(width);
            if (result < min || result > max)
            {
                throw new DefectException(DefectKind.ArithmeticOverflow,
                    $"result {result} exceeds the {WidthName(width)} range");
            }
            return result;
        }
    }
}

internal sealed class InterpreterUnknownException : Exception
{
    public InterpreterUnknownException(string message) : base(message) { }
}

/// <summary>
/// Control-flow signal for the conjecture sampler: evaluating a sampled input
/// reached a defect (<see cref="DefectKind"/>) — an arithmetic result left the
/// runtime range of its type, an integer width or the <c>Decimal</c> value
/// bound alike, or a divisor / index was invalid. The generated code throws on
/// these, so the conjecture is a genuine counter-example, not an interpreter
/// limitation.
/// <para>
/// Every defect site the interpreter owns raises THIS rather than a host
/// exception, so the kind comes from the site that knows it. See
/// <see cref="RuntimeDefects.KindOf"/> for the backstop that answers when no
/// site claimed one.
/// </para>
/// </summary>
internal sealed class DefectException : Exception
{
    public DefectException(DefectKind kind, string detail)
        : base(detail) => Kind = kind;

    public DefectKind Kind { get; }
}

/// <summary>
/// Control-flow signal for the conjecture sampler: a `check … rejects`
/// precondition rejected the sampled input, so the function never returns for
/// it and the sample is skipped rather than evaluated (#499).
/// </summary>
internal sealed class SampleRejectedException : Exception
{
    public SampleRejectedException() : base("sample rejected by check precondition") { }
}
