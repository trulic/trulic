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

/// <summary>
/// Finite seeded sampling of source claims. Supplied Decimal values and Rational
/// arithmetic remain exact; Integer operations enforce their runtime width.
/// A successful sample records its count and seed, never an exhaustive proof.
/// Unsupported evaluation and operational failures preserve loss instead of
/// becoming domain rejections or successful observations.
/// </summary>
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

    /// <summary>Which decline a <see cref="Outcome.Refused"/> result is.</summary>
    /// <remarks>
    /// The four are closed by four different kinds of work, so a reader owed
    /// "what would make this row answerable" cannot be handed one answer for
    /// all of them (#897). The dispatcher maps each to its own
    /// <c>VerificationFailureReason</c>; two of the four are the very families
    /// the reason vocabulary separates.
    /// </remarks>
    public enum Decline
    {
        /// <summary>The target is an <c>extern</c>: there is no Trulic body to
        /// evaluate, and sampling against the bundled implementation is not
        /// supported. The same boundary a proof meets as extern taint.</summary>
        ExternTarget,

        /// <summary>The target declares no body at all, so the interpreter has
        /// nothing to run.</summary>
        BodylessTarget,

        /// <summary>A binding the sampler cannot draw values for: a type that
        /// does not resolve, a raw <c>String</c>, or a base type no generator
        /// covers yet (#279). Closed by writing a generator, not by widening an
        /// encoder.</summary>
        BindingDomain,

        /// <summary>No sample reached the assertions — a <c>where</c> clause or
        /// a <c>check</c> rejected every attempt, or the case count drew none.
        /// Nothing was refused; the claim was never exercised.</summary>
        NoSampleReached,
    }

    /// <param name="Taken">On a <see cref="Outcome.Verified"/> result, the
    /// decision outcomes of the enclosing function's body that a sample ran
    /// (#1276), keyed as the emitter's branch table keys them; empty when a
    /// sample ran the body and took no decision, null when none ran it.</param>
    /// <param name="LandingThrew">On a <see cref="Outcome.Failed"/> result,
    /// whether the counter-example is a landing that threw (#751). Z3 does not
    /// read a landing's checks in a claim (the landing gate proves them), so
    /// the cross-check does not count such a failure against a proof
    /// (#1049).</param>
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
            // The tree as written carries no handling form; the rewriter
            // decides which matches are one, keyed by the match's location.
            RejectionSites.HandlingFormsByLocation(UfcsRewriter.RewriteModule(
                module, calleeEmits: UfcsRewriter.BuildCalleeEmits([module]))));

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups so the
    /// dispatcher amortises dictionary construction across every conjecture
    /// in the same module.
    /// </summary>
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

        // The seam is TOTAL: a conjecture always produces a row (#979). The
        // argument checks above stay outside it — a null argument is the
        // caller's defect, not a sample's.
        return RunGuarded(
            seed, () => SampleCore(conjecture, enclosingFunction, module, analysis, seed, caseCount, handlingForms));
    }

    /// <summary>
    /// The whole-call backstop. Everything it wraps outside the case loop —
    /// binding-type resolution, inherited alias checks, the width map — reads
    /// the DECLARATIONS and evaluates nothing of the author's program, so an
    /// exception here is a fault of the sampler and never a counter-example.
    /// The row is therefore <c>Unverified</c> unconditionally, with no case
    /// counted, and it carries the exception TYPE: the message alone leaves an
    /// internal fault unattributable.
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
                seed, 0, Reason: OperationalReason(escaped));
        }
    }

    /// <summary>The phrase a row carries when the claim's domain could not be
    /// evaluated on some of the samples drawn. ONE owner: the sampler writes it
    /// and the CLI asks a row whether it holds it, so a run that measured a
    /// narrower domain than the claim states does not render as a bare
    /// <c>PASS</c>.</summary>
    internal const string ExclusionMarker = "sample(s) left out";

    /// <summary>The count of samples whose domain could not be evaluated,
    /// rendered for a row's message. Silence would let a filter that throws on
    /// every draw read as a clean run over a narrow domain, so every return
    /// that can carry a count does — a `Failed` row that searched a tenth of
    /// the domain it states is the same claim as a `Verified` one. The
    /// generator-fault return is the exception: it reports a fault of the
    /// sampler, and no sample of the claim was measured.</summary>
    private static string Excluded(int count, int recordExhausted = 0) =>
        (count == 0
            ? ""
            : $"; {count} {ExclusionMarker} — the domain filter could not be evaluated on them")
        + (recordExhausted == 0
            ? ""
            : $"; {recordExhausted} {ExclusionMarker} — no record drawn within the budget passed its checks");

    /// <summary>How many cases the deterministic boundary phase needs to reach
    /// every ordered tuple it promises: one all-zero smoke case plus
    /// <c>radix^crossed</c>. Zero where there is nothing to cross.
    /// <para>ONE owner: <see cref="BoundaryIndex"/> ends the phase by asking
    /// this, so the length a row REPORTS and the length the schedule KEEPS
    /// cannot drift apart — the cap on how many bindings are crossed is applied
    /// here and nowhere else.</para></summary>
    private static int BoundaryPhaseLength(int radix, int crossedBindings)
    {
        if (radix <= 0 || crossedBindings <= 0) return 0;
        var crossed = Math.Min(crossedBindings, MaxCrossedBindings);
        var sweeps = Pow(radix, crossed - 1);
        if (sweeps >= int.MaxValue / radix) return int.MaxValue;
        return 1 + radix * sweeps;
    }

    /// <summary>The phrase a row carries when the case budget stopped the
    /// deterministic phase before it finished. ONE owner, read by the CLI
    /// beside <see cref="ExclusionMarker"/>.</summary>
    internal const string TruncationMarker = "boundary sweep did not finish";

    /// <summary>The note a row carries when the run's case count is below the
    /// phase length. A wide refined alias can carry twenty-one boundaries, whose
    /// pair phase is 401 cases against a default budget of 200, so the promise
    /// "every ordered pair is drawn" holds only for a run long enough to keep
    /// it. Silence would let a truncated sweep read as a completed one.
    /// <para>It counts CASES OF THE PHASE the run reached, which is not the
    /// number of samples the claim was evaluated on — a filter can exclude or
    /// reject any of them, and the row's own `sampled N cases` is that number.
    /// The two are separate nouns in the same sentence for that reason: a
    /// reader who took the phase number for coverage would be reading the schedule
    /// as the measurement.</para></summary>
    private static string Truncated(int phaseCases, int caseCount) =>
        phaseCases <= caseCount
            ? ""
            : $"; {TruncationMarker} — the phase is {phaseCases} case(s) and this run reached "
              + $"{caseCount}, so some boundary tuples were never drawn";

    /// <summary>
    /// The ADR-0009 defect an exception raised by a SAMPLE denotes, or
    /// <c>null</c> where it denotes none. A sample that reaches a defect is a
    /// counter-example; a sample that raises anything else is a limit of this
    /// interpreter rather than a verdict about the claim.
    /// <para>
    /// Two questions, answered in that order. The interpreter raises
    /// <see cref="DefectException"/> at every defect site it owns —
    /// <c>GuardOverflow</c>, <c>Div</c> — and that signal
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
        // An extern has no Trulic body the interpreter can evaluate, and
        // sampling against the bundled C# implementation is not supported
        // yet. Refuse up front (a widenable "can't-yet") with an actionable
        // message, instead of degrading to Unverified with a confusing
        // "function has no body" once the sampler reaches the implicit call.
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
        {
            return new Result(Outcome.Refused,
                $"a forall claim on extern `{enclosingFunction.Name}` requires sampling against the bundled implementation, " +
                "which is not yet supported; use `verify` with explicit known-answer vectors",
                seed, 0,
                // One branch, two declines. An `extern` is the boundary a proof
                // reports as extern taint; a body-less declaration is a body the
                // tier cannot read. The reader is owed the difference (#897).
                enclosingFunction.Kind == FunctionKind.Extern
                    ? Decline.ExternTarget
                    : Decline.BodylessTarget);
        }

        var functionsByName = analysis.FunctionsByName;
        var (bindings, refusal) = ResolveBindings(conjecture, analysis, seed);
        if (refusal is { } refused) return refused;

        // XOR-fold the 64-bit seed before casting to int so the upper
        // 32 bits aren't silently dropped. Two seeds that share the
        // lower 32 bits (e.g. derived from "X" / "Y" hashing to similar
        // truncations) would otherwise produce identical sample streams
        // and the seed-reproducibility contract would be observable
        // only up to half its bits.
        var rng = new Random(unchecked((int)(seed ^ (seed >> 32))));
        var interpreter = new Interpreter(enclosingFunction, functionsByName, handlingForms, analysis);
        // A refined alias narrows the type, so the base type's extremes are all
        // excluded and the alias's OWN bounds become the boundary. They are
        // read off the `check` clauses the binding already carries.
        var boundaries = bindings
            .Select(b => BoundariesFor(b.TypeName, b.AliasChecks))
            .ToList();
        // ONE schedule across the bindings. Each table can be a different size
        // — a `Decimal` beside an `Integer`, or a refined alias beside its base
        // — and a per-binding radix would put the two on different clocks, so
        // the pair `(Decimal's square-overflow magnitude, Integer.Max)` would
        // never be drawn. The widest table sets the radix and a narrower one
        // wraps inside it, which reaches every ordered tuple over the tables a
        // claim actually has.
        var sweepRadix = boundaries.Count == 0
            ? 0
            : boundaries.Max(b => b.Count - 1);
        // The independent sweep digits go to the WIDEST tables, not to the
        // leftmost bindings. `MaxCrossedBindings` caps how many bindings get
        // one, and a narrow table spends a whole digit on a factor of two — so
        // three `Boolean` bindings standing in front of two `Integer` ones
        // would take every digit and leave the numbers holding one coordinate
        // for the entire phase. A binding with no table at all takes no
        // coordinate: its values come from the random arm.
        var ranked = Enumerable.Range(0, bindings.Count)
            .Where(i => boundaries[i].Count > 0)
            .OrderByDescending(i => boundaries[i].Count)
            .ThenBy(i => i)
            .ToList();
        var crossedIndex = new int[bindings.Count];
        System.Array.Fill(crossedIndex, -1);
        for (int rank = 0; rank < ranked.Count; rank++) crossedIndex[ranked[rank]] = rank;
        var crossedCount = ranked.Count;
        // The boundary phase is `radix^crossed` cases long and the run stops at
        // its own case count, so a wide table can outlast the budget. The row
        // says so rather than reporting a clean sweep it did not finish.
        var phaseCases = BoundaryPhaseLength(sweepRadix, crossedCount);

        var casesRun = 0;
        var filterUnevaluated = 0;
        // Cases whose record the budget could not fill with a draw its checks
        // admit; left out, and counted, as a filtered sample is.
        var recordExhausted = 0;
        for (int caseIdx = 0; caseIdx < caseCount; caseIdx++)
        {
            // DRAWING the sample is the generator's work and not the author's
            // program, so it sits outside the classifying `try` below: a fault
            // here is the sampler's and never a counter-example. Unreachable
            // from `Sample`, which refuses a binding whose base type has no
            // generator before the loop starts, and no surface describes it as
            // an outcome.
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
                    // The host throws AliasValidationException here: a landing the
                    // function neither carries nor handles failed (#751), which is
                    // a counter-example as a defect is.
                    return new Result(Outcome.Failed,
                        $"counter-example at case {caseIdx}: {verdict.Escape!.Message}; "
                        + FormatAssignment(assignment) + Excluded(filterUnevaluated, recordExhausted),
                        seed, casesRun + 1, LandingThrew: true);
                default:
                    // ADR-0009: a sampled input that reaches a defect (overflow,
                    // divide by zero, out-of-bounds indexing) is a concrete
                    // counter-example, because the generated code throws for it.
                    // Anything else the sample raises is this interpreter's limit.
                    // One owner decides which, and it decides for every exception.
                    return EscapedSample(
                        verdict.Escape!, seed, casesRun + (verdict.Counted ? 1 : 0), verdict.Counted,
                        $"at case {caseIdx}",
                        "; " + FormatAssignment(assignment) + Excluded(filterUnevaluated, recordExhausted));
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

    /// <summary>
    /// Each binding the sampler draws, with the checks its type carries, or
    /// the refusal for the first binding it cannot draw.
    /// </summary>
    private static (List<DrawnBinding> Bindings, Result? Refusal) ResolveBindings(
        ForallBlock conjecture, ModuleAnalysis analysis, ulong seed)
    {
        // Resolve each binding's effective type. Raw String is refused
        // per the day-one generator scope. A refined alias contributes its
        // inherited `check` clauses (#458b): samples are drawn from the base
        // sort, so values the alias excludes must be filtered out or they
        // surface as impossible counter-examples.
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
            // Resolve through the alias chain across every module in scope so a
            // binding typed as a multi-hop alias, or an alias imported from a
            // sibling module (`type Rate: Decimal` in another module), collapses
            // to its primitive base — otherwise it is spuriously refused as a
            // type "for which no generator exists yet".
            var baseName = analysis.BaseTypeName(typeRef);
            // A shape or an entity is drawn field by field (#751), and only a
            // record its checks admit is kept: no path builds another.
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
                // The alias's checks also stand on the binding, so the
                // value lands at its parameter as any alias value does.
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

    private static readonly System.Threading.AsyncLocal<Action?> JudgedRowObserver = new();
    private static int _judgedRowObservers;

    /// <summary>
    /// Inside the returned scope, <paramref name="observer"/> runs in this
    /// async flow as each row of a judged case starts to evaluate. An
    /// exception it throws is one the row's evaluation raised, as an
    /// allocation failure would be.
    /// </summary>
    internal static IDisposable ObserveJudgedRowsForTests(Action observer)
    {
        var previous = JudgedRowObserver.Value;
        JudgedRowObserver.Value = observer;
        System.Threading.Interlocked.Increment(ref _judgedRowObservers);
        return new ObserverScope(() =>
        {
            JudgedRowObserver.Value = previous;
            System.Threading.Interlocked.Decrement(ref _judgedRowObservers);
        });
    }

    private sealed class ObserverScope(Action onDispose) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0) onDispose();
        }
    }

    /// <param name="Counted">Whether the case reached the assertions, so a
    /// counter-example it raises counts it.</param>
    internal readonly record struct CaseVerdict(CaseKind Kind, bool Counted, Exception? Escape = null);

    /// <summary>
    /// One assignment judged against the claim: outside its domain, reaching no
    /// row, holding, or failing. The sampler and the witness replay share it, so
    /// both read the domain, the rows and the defects by one rule.
    /// </summary>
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
            // The DOMAIN — the `where` clause and the binding's refined-alias
            // `check` clauses — is an ANTECEDENT, and it excludes every input on
            // which it raises a DEFECT: the claim says nothing about such an
            // input, so it is left out exactly as a false filter leaves it out
            // (reference 6.9.3). Any OTHER exception here is this interpreter's
            // limit and reaches the outer catch.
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
            // Rows are independent claims: a row whose invocation rejects this
            // sample (#499 — a check precondition, the enclosing function's or
            // an inlined callee's) is vacuous for it, but the remaining rows
            // must still be evaluated. A sample counts only if at least one row
            // actually evaluated.
            var anyRowEvaluated = false;
            foreach (var assertion in conjecture.Assertions)
            {
                bool holds;
                try
                {
                    interpreter.BeginJudgedRun();
                    if (_judgedRowObservers > 0) JudgedRowObserver.Value?.Invoke();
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
            // A rejection raised outside the row loop — from the `where`
            // clause's own function calls — filters the whole sample, exactly
            // like a false `where`.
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

    // Evaluate each binding's inherited alias `check` clauses (expressed
    // against `value`) for the drawn sample. False → the sample is not a
    // legal inhabitant of the refined type. A clause the interpreter cannot
    // evaluate surfaces as InterpreterUnknownException → Unverified, matching
    // the encoder's failure mode for the same construct.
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
        // The slots the typing pass bound the row's inputs to. A transition's
        // claim (#744) runs on its hidden function, whose rows are built from
        // the transition's: the pass bound those with the state as the
        // receiver, and the hidden function takes the state as its first
        // parameter, so its rows bind position by position to its parameters.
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

        // Tuple inputs evaluate in the conjecture's `binding` env (so a
        // bare name like `n` resolves to its sampled value), but the
        // enclosing function's body is inlined in a FRESH env containing
        // only its own parameters — the function body must not see the
        // conjecture's forall bindings or unrelated names from the caller.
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

            // #499 — the function only returns for inputs its `check … rejects`
            // preconditions accept; a rejected input can never witness a
            // counter-example against the returned value.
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



    /// <summary>
    /// What a generator needs to know about one sampled type: the range it
    /// occupies, its unit step, the smallest magnitude it can hold, and how a
    /// value outside the boundary phase is drawn. ONE row per type name, read
    /// by every consumer — the accept check, the boundary derivation and the
    /// random arm — so a type reaches all three or none.
    /// </summary>
    /// <param name="Smallest">Equal to <paramref name="One"/> for a
    /// whole-number type; for a <c>Decimal</c> it is one unit at the
    /// representation's scale limit (language reference §3.1.4).</param>
    private readonly record struct NumericDomain(
        decimal Min, decimal Max, decimal One, decimal Smallest, bool Fractional);

    /// <param name="Fixed">The boundary table for a type whose values are not
    /// magnitudes, listed rather than derived. Index 0 is the value the
    /// all-zero smoke case takes, and every entry after it is a CROSSED
    /// coordinate — so a two-valued type repeats its smoke value there, and
    /// both of its values are paired with each of a numeric binding's
    /// boundaries. Null for a type whose table is derived from
    /// <paramref name="Domain"/>.</param>
    private sealed record Generator(
        NumericDomain? Domain,
        Func<Random, object> Random,
        IReadOnlyList<object>? Fixed = null);

    /// <summary>The scale limit a <c>Decimal</c> holds, from which its smallest
    /// magnitude is computed (§3.1.4: <c>0 ≤ s ≤ 28</c>).</summary>
    private const int DecimalScaleLimit = 28;

    /// <summary>
    /// Every type this sampler generates for, and the whole of what it knows
    /// about each. A binding whose base type is absent is refused; a name
    /// present here reaches the boundary derivation and the random arm alike.
    /// </summary>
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
            // The range is the CONTRACT's (#910): §3.1.4 states the magnitude a
            // `Decimal` holds, and the generator samples that statement rather
            // than a host constant.
            ["Decimal"] = new Generator(
                new NumericDomain(
                    -SmtTypeMapping.DecimalCoefficientBound,
                    SmtTypeMapping.DecimalCoefficientBound,
                    1m,
                    UnitAtScale(DecimalScaleLimit),
                    Fractional: true),
                rng => RandomDecimal(rng)),
            // A Boolean has no magnitude, so its table is written out. `false`
            // is the smoke value AND a crossed coordinate: without the repeat
            // it would take the only non-zero slot, `true` would never be
            // drawn beside a numeric extreme, and a claim false at
            // `(Decimal.Max, true)` would rest on the random arm's coin.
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

    /// <summary>One unit at the given scale: <c>10⁻ˢ</c>, built rather than
    /// typed, because a miscounted zero in a 28-digit literal is invisible.</summary>
    private static decimal UnitAtScale(int scale)
    {
        var unit = 1m;
        for (var i = 0; i < scale; i++) unit /= 10m;
        return unit;
    }

    /// <summary>Every type name the generator answers for, derived from the one
    /// table rather than listed beside it.</summary>
    internal static IReadOnlyList<string> GeneratedTypeNames => Generators.Keys.ToList();

    /// <summary>
    /// The deterministic boundary values a binding's generator draws before it
    /// drifts into uniform random territory. Empty for a type whose whole
    /// domain is the random branch.
    /// <para>
    /// The extremes are the FULL runtime range of the type (ADR-0009): a
    /// clamped generator cannot witness the overflow defect at all. Beside them
    /// sits a magnitude whose SQUARE leaves the range, so a two-operand body
    /// reaches the trap, and the SMALLEST magnitude, which is where a
    /// <c>Decimal</c> rounds rather than throwing.
    /// </para>
    /// <para>
    /// A refined alias narrows the type, so every base extreme is excluded and
    /// the alias's own bounds become the boundary. The numeric literals its
    /// <c>check</c> clauses carry are added, with their neighbours a unit step
    /// away, so a claim false at the alias's own edge is drawn rather than
    /// missed.
    /// </para>
    /// </summary>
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
                // Two steps, because a bound can be named either way. The UNIT
                // step is the neighbour of an inclusive whole-number bound; the
                // ADJACENT step is the next value the type can represent, which
                // is what a STRICT bound admits — `value < 1.0` admits
                // `0.9999999999999999999999999999` and nothing between, and a
                // whole-unit step lands on 0.0 instead, a value the claim is
                // rarely false at. They coincide on a whole-number type.
                //
                // Each step is taken only where the neighbour EXISTS. At the
                // type's own extreme it leaves the range, and computing it
                // would raise the defect this generator exists to hunt, before
                // the filter below could discard the value.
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

    /// <summary>The step to the next value the type can represent AT a given
    /// magnitude. A <c>Decimal</c> keeps a fixed number of significant digits,
    /// so its finest step is absorbed near a large value — <c>100.0 + 10⁻²⁸</c>
    /// rounds back to <c>100.0</c>, and the legal predecessor of a strict
    /// <c>value &lt; 100.0</c> is <c>99.99999999999999999999999999</c>. Widened
    /// from the type's smallest magnitude until it MOVES the value, so the
    /// scale is read off the value rather than assumed.
    /// <para>Equal to the unit step on a whole-number type, where the two
    /// notions of "adjacent" coincide.</para></summary>
    private static decimal AdjacentStep(decimal value, NumericDomain domain)
    {
        var step = domain.Smallest;
        while (step < domain.One && value + step == value) step *= 10m;
        return step;
    }

    /// <summary>Every numeric value a refined alias's `check` clauses name, in
    /// the SIGN the clause wrote it. `value >= -1000000.0` names the lower
    /// edge, and the parser holds that as a unary minus over a positive
    /// literal, so a walk that collected bare literals would add the upper edge
    /// twice and never draw the lower one.
    /// <para>An over-approximation on purpose: a literal that is not an edge
    /// costs one extra boundary, and a missing edge costs the counter-example
    /// the alias declares.</para></summary>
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

    /// <summary>The value a node denotes where it denotes one on its own: a
    /// numeric literal, or a unary <c>-</c>/<c>+</c> over one. Null for
    /// everything else, including a literal that is already the operand of such
    /// a unary — that operand is read through its parent, so a negated bound is
    /// not also collected unsigned.</summary>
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

    /// <summary>One expression and every node under it, on the shared walk so a
    /// new node kind is visited without a case here. The ROOT is yielded too: a
    /// `check` whose condition is a bare literal is a node like any other.
    /// <para>A unary numeral's operand is skipped, so the value is read once,
    /// with its sign.</para></summary>
    private static IEnumerable<AstNode> SelfAndDescendants(AstNode root)
    {
        yield return root;
        if (root is UnaryExpr { Operand: LiteralExpr }) yield break;
        foreach (var child in AstWalk.Children(root))
        {
            foreach (var node in SelfAndDescendants(child)) yield return node;
        }
    }

    /// <summary>The smallest power of ten whose SQUARE leaves the range, so a
    /// two-operand product overflows. Derived, so every numeric type gets one
    /// rather than one type getting a hand-picked literal.</summary>
    private static decimal RootBelow(decimal max)
    {
        // `magnitude > max / magnitude` rather than `magnitude * magnitude > max`:
        // the square is the value that must LEAVE the range, so computing it
        // here would throw the defect this magnitude exists to provoke.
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

    /// <summary>
    /// Which boundary a binding takes at a case, or null once the boundary
    /// phase is over and the draw is uniform random.
    /// <para>
    /// Boundary-first, so a failure is found deterministically before the
    /// random draws start. Case 0 is an all-zero smoke case across every
    /// binding. After it the cases walk the non-zero boundaries in SWEEPS:
    /// the first-RANKED binding takes the sweep's position, and each later rank
    /// takes that position shifted by a DIGIT of the sweep number, read in base
    /// <c>Count - 1</c>. Sweep 0 is every digit zero, so every binding moves in
    /// lockstep and holds the same extreme at once; the digits then vary
    /// independently, so the bindings' offsets are crossed rather than tied to
    /// one another.
    /// </para>
    /// <para>
    /// What that buys, and what it does not. One binding takes a single pass.
    /// Two bindings reach every ordered PAIR of non-zero boundaries, and three
    /// reach every ordered TRIPLE, in <c>(Count - 1)²</c> and
    /// <c>(Count - 1)³</c> cases. Beyond three, rank <c>k</c> reads digit
    /// <c>k</c> of a sweep number the phase never grows enough to fill, so
    /// ranks past the third repeat rank 0's coordinate: the enumeration
    /// covers the sub-cube over the first three bindings, and the random arm
    /// draws small values for the rest. A run also stops at its own case count,
    /// which is below the triple phase for the widest table.
    /// </para>
    /// </summary>
    internal static int? BoundaryIndex(
        int caseIdx, int crossedRank, int crossedCount, int count, int sweepRadix)
    {
        // A rank of -1 is a binding the ranking left OUT of the crossed set, so
        // it has no digit of its own and takes the random arm from case 1 on.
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

    /// <summary>How many bindings the boundary phase crosses exhaustively. The
    /// phase costs <c>(Count - 1)ᵏ</c> cases, so a fourth binding would put the
    /// widest table past ten thousand.</summary>
    internal const int MaxCrossedBindings = 3;

    /// <summary>SATURATING, not wrapping. A refined alias can name enough
    /// literals to push a three-binding radix past 1290, where <c>radix³</c>
    /// leaves <c>int</c>: a negative phase length would send every case after
    /// the smoke case to the random arm AND read as shorter than the budget, so
    /// the row would report a completed sweep it never drew. Saturating keeps
    /// the phase active and the truncation note honest.</summary>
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

    /// <summary>One name the sampler draws: a scalar binding by its base
    /// type, with the alias checks it inherits, or a record by its
    /// generator.</summary>
    private sealed record DrawnBinding(
        string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks, ValueGen? Record = null);

    /// <summary>
    /// How a value of one type is drawn inside a record (#751): a scalar
    /// from its base type's generator, filtered by the alias checks it
    /// inherits; a list of up to <see cref="MaxDrawnListLength"/> elements;
    /// a shape or an entity field by field, kept only when its own checks
    /// pass. Built once per claim, before any case is drawn.
    /// </summary>
    private abstract record ValueGen
    {
        /// <summary>Whether a draw can be refused by a check, here or in a
        /// value it holds.</summary>
        public abstract bool HasChecks { get; }
    }

    private sealed record ScalarGen(
        string BaseType, IReadOnlyList<CheckClause> AliasChecks, List<object> Boundaries) : ValueGen
    {
        public override bool HasChecks => AliasChecks.Count > 0;
    }

    /// <param name="Element">Null where the element is a record nested
    /// past <see cref="MaxRecordDepth"/>: the list is drawn empty there,
    /// which ends a type that holds a list of itself.</param>
    private sealed record ListGen(ValueGen? Element) : ValueGen
    {
        public override bool HasChecks => Element?.HasChecks == true;
    }

    /// <param name="AliasChecks">The checks an alias over the record adds
    /// (<c>type Rich: Account check value.Balance &gt;= 1000.0</c>), read
    /// with <c>value</c> bound to the drawn record: a draw is kept only when
    /// they hold too (review B2).</param>
    private sealed record RecordGen(
        string TypeName,
        IReadOnlyList<(string Name, ValueGen Gen)> Fields,
        IReadOnlyList<CheckClause> Checks,
        IReadOnlyList<string> EqualityFields,
        IReadOnlyList<CheckClause> AliasChecks) : ValueGen
    {
        public override bool HasChecks => Checks.Count > 0 || AliasChecks.Count > 0 || Fields.Any(f => f.Gen.HasChecks);
    }

    /// <summary>How deep records nest inside the record a binding draws.
    /// A field past it refuses the binding; a list past it is drawn empty.</summary>
    internal const int MaxRecordDepth = 3;

    /// <summary>The longest list a record's field is drawn with.</summary>
    internal const int MaxDrawnListLength = 3;

    /// <summary>The draws one binding's record may take, nested records and
    /// list elements included, before its case is left out. Bounded, because
    /// a cross-field check is filtered rather than solved.</summary>
    internal const int RecordDrawBudget = 256;

    /// <summary>The shape or the entity <paramref name="type"/> names, through
    /// any alias; null for every other type.</summary>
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

    /// <summary>The same, of a type the binder resolved.</summary>
    private static AstNode? RecordDeclarationOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolvedDeclarationOf(type)?.Declaration is (ShapeDecl or EntityDecl) and var declaration
            ? declaration
            : null;

    /// <summary>The fields a value of a shape or an entity compares by
    /// (§3.7.5), read off its declaration: every field of a shape, an
    /// entity's identity.</summary>
    internal static IReadOnlyList<string> EqualityFieldsOf(AstNode declaration) => declaration switch
    {
        EntityDecl entity => EntityIdentityAnalyzer.ResolveForCodeGen(entity),
        ShapeDecl shape => shape.Fields.Select(f => f.Name).ToList(),
        _ => [],
    };

    /// <summary>
    /// The generator for a value of <paramref name="type"/>, or why there is
    /// none, phrased to follow "binding `b` is of type `T`, ". The type is the
    /// one the binder resolves, and a record's field is the type its own
    /// declaration names, read in its own module at the record's type
    /// arguments (<see cref="ModuleAnalysis.MemberTypeOf"/>): an imported
    /// <c>Account</c>'s <c>Amount: Signed</c> draws its module's
    /// <c>Signed</c>, never this module's alias of that name (Codex P2 on
    /// #1286), and <c>Box&lt;Integer&gt;</c>'s <c>Item: T</c> draws an
    /// <c>Integer</c>. One with no generator refuses as any field does.
    /// </summary>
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
                // Each record on the way out names the field that holds the
                // type with no generator.
                return (null,
                    $"whose field `{field.Name}` is of type `{(fieldType?.Type ?? field.Type).Format()}`, {fieldGen.WhyNot}");
            }
            // A record's own check literals are boundaries of the fields it
            // reads, so a check's edge is drawn rather than missed. Over-
            // approximate on purpose, as for an alias.
            if (fieldGen.Gen is ScalarGen scalar && checks.Count > 0)
                fieldGen = (scalar with { Boundaries = EquivalenceBoundaries(scalar.BaseType, [.. scalar.AliasChecks, .. checks], equivalenceLiterals) }, null);
            drawnFields.Add((field.Name, fieldGen.Gen!));
        }
        // A type that names the record through an alias narrows it with the
        // alias's own checks, each alias on the chain's.
        return (new RecordGen(name, drawnFields, checks, EqualityFieldsOf(declaration), analysis.AliasChecksOf(type)), null);
    }

    /// <summary>
    /// One value from <paramref name="gen"/>, or null when the budget ran out
    /// before a draw passed its checks. A scalar takes a boundary a third of
    /// the time and the random arm otherwise; a record keeps a draw only when
    /// each of its checks holds of it, and a check that raises a defect or a
    /// rejection admits nothing, as the host's guard would build nothing.
    /// </summary>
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
                    // A check the interpreter cannot read throws, and the
                    // case is unverified, never drawn from a wider domain.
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

    /// <summary>A variant of a union, as a value (#744): payload-free, or
    /// with its payload in field order (local recheck R3).</summary>
    internal sealed record VariantValue(string Union, string Variant, IReadOnlyList<object>? Payload = null)
    {
        public override string ToString() =>
            Payload is { Count: > 0 } payload
                ? $"{Variant}({string.Join(", ", payload.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)))})"
                : Variant;
    }

    /// <summary>A shape or entity value: its type, its fields by name in
    /// declaration order, and the fields its declared equality compares
    /// (§3.7.5): every field of a shape, an entity's identity; null compares
    /// every field.</summary>
    internal sealed record RecordValue(
        string TypeName, IReadOnlyDictionary<string, object> Fields, IReadOnlyList<string>? EqualityFields = null)
    {
        public override string ToString() =>
            $"{TypeName} {{ {string.Join(", ", Fields.Select(f => $"{f.Key}: {Show(f.Value)}"))} }}";
    }

    /// <summary>A value as a counter-example names it: a record by its
    /// fields, a list by its items, a scalar by its invariant text.</summary>
    internal static string Show(object? value) => value switch
    {
        RecordValue record => record.ToString(),
        string text => text,
        System.Collections.IEnumerable items =>
            $"[{string.Join(", ", items.Cast<object?>().Select(Show))}]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    /// <summary>What one call of a function did: returned a value, was
    /// rejected by a <c>check</c> clause, its own or a callee's, or could not
    /// be evaluated.</summary>
    internal abstract record CallOutcome
    {
        private CallOutcome() { }

        public sealed record Returned(object Value) : CallOutcome;

        /// <summary><paramref name="Owner"/> is the function whose
        /// <paramref name="Check"/> rejected, and <paramref name="Arguments"/>
        /// its parameters' values there, which the payload reads. A callee's
        /// rejection propagates unchanged, because the interpreter declines a
        /// <c>match</c> that handles one.</summary>
        public sealed record Rejected(
            FunctionDecl Owner, CheckClause Check, IReadOnlyDictionary<string, object> Arguments) : CallOutcome;

        public sealed record Unknown(string Why) : CallOutcome;

        /// <summary>A value landed at <paramref name="Type"/> (an alias, a shape or an entity), failed
        /// <paramref name="Check"/>, and the function's <c>rejects</c> clause
        /// carries that rejection, so the call rejects with it (#751).</summary>
        public sealed record LandingRejected(CheckedType Type, CheckClause Check) : CallOutcome;
    }

    /// <summary>
    /// Runs <paramref name="function"/> once on <paramref name="arguments"/>
    /// with the interpreter the sampler uses, checks first. The mutation
    /// equivalence prover reads the original's answer at the input Z3 found,
    /// so the row it suggests states what the function does there (#922).
    /// <paramref name="function"/> comes from the UFCS-lowered tree, whose
    /// matches carry their handling forms. <paramref name="callable"/> answers
    /// the calls the body makes, imports included; it defaults to the
    /// module's own functions.
    /// </summary>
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

    /// <summary>
    /// Tiny tree-walking interpreter — covers the same expression surface as
    /// the SMT encoder, but produces concrete CLR values instead of Z3
    /// formulas.
    /// </summary>
    private sealed partial class Interpreter
    {
        private readonly FunctionDecl _enclosing;
        private readonly IReadOnlyDictionary<string, FunctionDecl> _functionsByName;
        // The handling forms of a tree read as written, by match location;
        // null when the tree is the rewritten one, whose matches carry them.
        private readonly IReadOnlyDictionary<SourceLocation, RejectionHandling>? _handlingForms;
        // The analysis that typed the enclosing module: the unions whose
        // variants a value may name (#744). Null reads no landing and no
        // alias `.Value` (R2.10). A node it did not type (an imported
        // callee's) reads neither, as before.
        private readonly ModuleAnalysis? _analysis;
        private readonly bool _equivalence;
        private readonly EquivalenceCalls? _equivalenceCalls;
        private readonly Func<AstNode, int, bool>? _readsAliasValue;
        private readonly Dictionary<AstNode, (SubjectMemberBindings Bindings, bool AliasResult)> _predicateBindings
            = new(ReferenceEqualityComparer.Instance);
        private (SubjectMemberBindings Bindings, bool AliasResult, object Result)? _predicateSubject;
        // The functions whose bodies or checks are running, innermost last.
        // Empty while a row's inputs are evaluated. A null frame is a lambda's
        // body: the emitted lambda raises through no clause (#751).
        private readonly List<FunctionDecl?> _frames = new();

        public Interpreter(
            FunctionDecl enclosing,
            IReadOnlyDictionary<string, FunctionDecl> functionsByName,
            IReadOnlyDictionary<SourceLocation, RejectionHandling>? handlingForms,
            ModuleAnalysis? analysis = null, bool equivalence = false, EquivalenceCalls? equivalenceCalls = null)
        {
            _equivalence = equivalence;
            _equivalenceCalls = equivalenceCalls;
            _enclosing = enclosing;
            _functionsByName = functionsByName;
            _handlingForms = handlingForms;
            _analysis = analysis;
            _readsAliasValue = analysis is null ? null : SmtEncoder.AliasValueReadsOf(analysis);
        }

        /// <summary>Run what follows as <paramref name="function"/>'s own
        /// code, until <see cref="Leave"/>: its checks and body.</summary>
        public void Enter(FunctionDecl function) => _frames.Add(function);

        /// <summary>Run what follows as a lambda's body, until
        /// <see cref="Leave"/>: a landing there that fails throws on the host,
        /// whatever the enclosing function's clause carries.</summary>
        private void EnterLambda() => _frames.Add(null);

        public void Leave() => _frames.RemoveAt(_frames.Count - 1);

        // The decision outcomes of the enclosing function's own body that a
        // sample ran (#1276), as the emitted body records them: an `if` 1
        // then / 0 else (an `else`-less one's false side too), a match arm by
        // its index among all the arms, and a guard leaf 2i false / 2i+1 true
        // where it was evaluated. A callee's outcomes, and the enclosing
        // function's when it runs as its own callee, are not its body's.
        // Only a run an assertion judged is credited: what a `where` filter,
        // an alias check or a run a check rejected partway ran is the
        // current run's until the assertion judges it (CommitJudgedRun).
        private readonly HashSet<Coverage.OutcomeKey> _taken = new();
        private readonly HashSet<Coverage.OutcomeKey> _running = new();
        private bool _runEntered;
        private readonly Dictionary<AstNode, Coverage.OutcomeKey> _guardLeaves = new(ReferenceEqualityComparer.Instance);
        private bool _bodyEntered;

        // A lambda's frame is passed over: a lambda the enclosing body runs
        // is the body's own code, so its decisions are the body's, as the
        // emitted body records them. One in a callee's lambda is not.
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

        /// <summary>Notes that a sample passed the checks of the running
        /// function and runs its body.</summary>
        public void MarkBodyEntered() => _runEntered |= InEnclosingBody;

        /// <summary>Starts a run an assertion judges: what ran before it
        /// (a <c>where</c> filter, an alias check, a row a check rejected) is
        /// not the run's.</summary>
        public void BeginJudgedRun()
        {
            _running.Clear();
            _runEntered = false;
        }

        /// <summary>The assertion judged the run: what it ran is credited.</summary>
        public void CommitJudgedRun()
        {
            _taken.UnionWith(_running);
            _bodyEntered |= _runEntered;
            BeginJudgedRun();
        }

        /// <summary>The outcomes of the enclosing body a sample ran, in
        /// source order; null when no sample ran the body.</summary>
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
            var convert = ConverterFor(ConversionFor(node));
            var value = convert(EvalNode(node, env));
            if (_guardLeaves.Count > 0 && value is bool leafValue && _guardLeaves.TryGetValue(node, out var leaf))
                Took(new SourceLocation(leaf.Line, leaf.Column), leaf.Kind, leaf.OutcomeId + (leafValue ? 1 : 0));
            if (_analysis is not null)
                Land(node, value);
            return value;
        }

        /// <summary>
        /// Run each alias check <paramref name="node"/>'s value lands at
        /// (R2.10, #751), as the emitted program does. A failing check the
        /// running function's <c>rejects</c> clause carries rejects the call,
        /// so the sample is excluded as for a callee's <c>check</c>; any other
        /// failing check throws on the host, which is a counter-example. A
        /// row input that fails its parameter's alias never reaches the
        /// function, so it is excluded as well. A landing in a lambda's body
        /// raises through no clause, so a failing one throws.
        /// </summary>
        private void Land(AstNode node, object value)
        {
            foreach (var (alias, declaring) in LandingSites.LandingsAt(node, _analysis!))
                LandAt(CheckedType.Of(alias), declaring, value, ValueEnv(value));
            // A record literal or a `with` builds the record, and its guard
            // runs the record's checks there (#751).
            if (value is RecordValue built && LandingSites.RecordLandingAt(node, _analysis!) is { } record)
                LandAt(record.Record, record.Declaring, value, RecordEnv(built));
        }

        private void LandAt(CheckedType type, ModuleDecl declaring, object value, Dictionary<string, object> checkEnv)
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
                throw new LandingThrewException(type, check, value);
            }
        }

        /// <summary>The environment a record's checks read: each field by
        /// its name, and the record as <c>self</c>.</summary>
        public static Dictionary<string, object> RecordEnv(RecordValue record)
        {
            var env = new Dictionary<string, object>(record.Fields, StringComparer.Ordinal);
            env.TryAdd("self", record);
            return env;
        }

        /// <summary>Whether each of <paramref name="checks"/> holds in
        /// <paramref name="env"/>, for a value the sampler draws. A check
        /// that raises a defect or a rejection admits nothing, as the host's
        /// guard throws there; one this interpreter cannot read is its limit
        /// and stays an <see cref="InterpreterUnknownException"/>.</summary>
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
            // The sampler holds no `Option` value, so a read the typed table
            // takes as an `Option`'s payload (#1360) is out of its scope.
            if (_analysis?.Typed.Unwraps(node) == true)
                throw new InterpreterUnknownException("a read of an `Option`'s payload under a guard");
            switch (node)
            {
                // An alias's `.Value` is the value itself: the interpreter
                // holds an alias value as its base, and a landing ran its
                // checks when it was made.
                case MemberAccessExpr member when _readsAliasValue?.Invoke(member, 0) == true:
                    return Eval(member.Object, env);
                case QualifiedIdentifierExpr path when _predicateSubject?.Bindings.Contains(path) == true:
                    return EvalQualifiedPath(path, env, path.Parts.Count);
                case QualifiedIdentifierExpr { Parts.Count: 2 } path
                    when _readsAliasValue?.Invoke(path, 1) == true && env.TryGetValue(path.Parts[0], out var aliased):
                    return aliased;
                case LiteralExpr lit:
                    return EvalLiteral(lit);
                case ListExpr list when _enclosing.Capabilities.Contains("Collation", StringComparer.Ordinal):
                    return list.Elements.Select(element => Eval(element, env)).ToList();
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
                case TableExpr table when _equivalence:
                    return EvalEquivalenceTable(table, env);
                case ReturnStatement ret:
                    return Eval(ret.Value, env);
                case MemberAccessExpr member when ReadField(member, env) is { } field:
                    return field;
                case QualifiedIdentifierExpr q when VariantValueOf(q, env) is { } variant:
                    return variant;
                case QualifiedIdentifierExpr { Parts.Count: >= 2 } path
                    when env.ContainsKey(path.Parts[0]):
                    return EvalQualifiedPath(path, env, path.Parts.Count);
                default:
                    throw new InterpreterUnknownException($"expression form `{node.GetType().Name}`");
            }
        }

        /// <summary>
        /// A payload-free variant named as a value (<c>Status.Paid</c>, or the
        /// <c>Status.Variants.Paid</c> spelling a transition's claim writes,
        /// #744): every value of that variant is that value (§3.7.5), so it
        /// is the variant's name. Null for any other name, which stays outside
        /// this interpreter's surface.
        /// </summary>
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

        /// <summary>
        /// A case with a payload built by a call (<c>Hold(n)</c>,
        /// <c>Room.Variants.Hold(n)</c>) or a record literal
        /// (<c>Checking { Rid: 1, Nights: n }</c>), #744: the case, whose
        /// field values in field order the caller evaluates. Null for any
        /// other node, and without an analysis.
        /// </summary>
        private PayloadCaseConstruction.Built? PayloadCaseOf(AstNode node, Dictionary<string, object> env) =>
            _analysis is null
                ? null
                : PayloadCaseConstruction.Of(
                    node, _analysis.EffectiveVariantsOf, PayloadCaseConstruction.TableUnionOf(_analysis),
                    PayloadCaseConstruction.CallsOf(_analysis), env.ContainsKey);

        /// <summary>A field of a record value, which only a mutation witness
        /// binds (#922); null for anything else, which stays outside this
        /// interpreter's surface.</summary>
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

        /// <summary>A record's field, or a list's or string's <c>Length</c>; null for
        /// any other member, which stays outside this interpreter.</summary>
        private static object? Member(object value, string name) => value switch
        {
            RecordValue record when record.Fields.TryGetValue(name, out var field) => field,
            System.Collections.IList list when name == "Length" => (BigInteger)list.Count,
            string text when name == "Length" => (BigInteger)Trulic.Runtime.TrulicString.Length(text),
            _ => null,
        };

        /// <summary>The shape or the entity a record literal builds; null for
        /// any other literal, or without an analysis.</summary>
        private AstNode? RecordDeclarationOfNode(ConstructExpr construct)
        {
            if (_analysis is null || construct.OptionAliasWrap) return null;
            if (_analysis.Typed.TypeOf(construct) is { } typed
                && _analysis.DeclarationOf(typed)?.Declaration is (ShapeDecl or EntityDecl) and var declared)
                return declared;
            return RecordDeclarationOf(construct.Type, _analysis);
        }

        /// <summary>A record literal (#751): each field the literal names, a
        /// default for one it leaves out. The record's checks run where the
        /// literal is evaluated, as its landing.</summary>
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

        /// <summary>A <c>with</c> over a record: the base's fields, the named
        /// ones replaced. The record's checks run again where it is
        /// evaluated, as its landing.</summary>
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
                    // A STATEMENT-shaped match, in either spelling the parser
                    // produces. Every arm of one returns — that is what makes
                    // it statement-shaped (<see cref="BlockReturnSemantics"/>)
                    // — so its value is the block's value. This is also the
                    // only position a block-bodied arm can occupy: the
                    // analyzer rejects one in an expression-position match.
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

        /// <summary>
        /// First-match evaluation of a <c>match</c>, over the value kinds this
        /// interpreter holds.
        /// </summary>
        /// <remarks>
        /// <para><b>What it reads.</b> The subject is evaluated ONCE and every
        /// arm tests that value. Two pattern forms take it: the wildcard, and a
        /// literal compared with the interpreter's own
        /// <see cref="ValueEquals"/>, so a pattern and a <c>==</c> answer
        /// alike. A <c>when</c> guard runs after the pattern and must yield a
        /// Boolean; an arm whose guard is false is not taken, and the search
        /// continues. A guard and a body read the subject by the name the
        /// enclosing declaration gave it (#601), so no arm needs an
        /// environment of its own. An arm body is an expression or a block, the
        /// latter through <see cref="EvalBlock"/>.</para>
        /// <para><b>Which scalar arm forms stay unread.</b> The non-variant arm
        /// grammar is the wildcard, comparison predicates and literals
        /// (language reference §4.7.6). Of those, a COMPARISON-PREDICATE arm
        /// is not read and refuses with the form named. Signed literal patterns
        /// are ordinary literals and are read here and by the symbolic tier.</para>
        /// <para><b>Where this tier and the symbolic one differ.</b>
        /// <see cref="SmtExprEncoder"/>'s <c>PatternPredicate</c> reads a third
        /// form — a union variant, bare or destructuring a payload — which this
        /// tier does not, and cannot: the generators draw Integer, Decimal,
        /// Boolean and records built from them, and no union, so no union
        /// value exists for a subject to hold. A conjecture whose BINDING is a
        /// union is refused before the interpreter runs, with
        /// <see cref="Decline.BindingDomain"/> naming the missing generator; a
        /// union reached any other way stops at the VALUE form, before any
        /// pattern is consulted.</para>
        /// <para>Every other pattern form raises
        /// <see cref="InterpreterUnknownException"/> naming the form, so the
        /// row is <c>Unverified</c> rather than matched too often. A subject no
        /// arm takes declines too, and the comment at that line says why it is
        /// a decline rather than a counter-example.</para>
        /// </remarks>
        private object EvalMatch(MatchExpr match, Dictionary<string, object> env)
        {
            // The handling form's kind arms answer a rejection, which this
            // interpreter reads as a rejected sample, never as an arm. Which
            // matches are the form is the rewriter's decision, read off the
            // node or, for a tree as written, by the match's location.
            var handled = RejectionSites.HandlingOf(match, _handlingForms)?.Errors;
            if (handled is not null)
                throw new InterpreterUnknownException(
                    $"match over a rejecting call, whose arms name the kinds of `{handled.Name}`");
            var subject = Eval(match.Subject, env);

            // Every arm in source order, not MatchArmSubsumption.LiveArms: this
            // runs the match as the host does, first match wins, so an arm the
            // emitter drops is one an earlier arm always takes first, and it is
            // never reached here.
            for (var armIndex = 0; armIndex < match.Arms.Count; armIndex++)
            {
                var arm = match.Arms[armIndex];
                // A lowercase name at the top of an arm takes every subject
                // and binds it whole (#1241, D16), for the guard and the body.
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

            // The emitted program does not stop here: an unguarded scalar match
            // that closes nothing is a WARNING (TRULIC2102), so it compiles, and
            // its C# throws `InvalidOperationException("Non-exhaustive match")`
            // on an uncovered value. This tier declines instead of calling that
            // a counter-example, because a counter-example is a DEFECT and the
            // defect set is the language's, not this tier's
            // (`RuntimeDefects.DefectKind` holds three members, none of them
            // this). Reporting Unverified keeps the row conservative; naming it
            // a fourth defect is a language change, not a sampler change.
            throw new InterpreterUnknownException(
                "no `match` arm took the subject; the emitted program throws "
                + "`Non-exhaustive match` on this input");
        }

        /// <summary>
        /// Whether an arm's pattern takes <paramref name="subject"/>, adding
        /// the names it binds to <paramref name="bindings"/>.
        /// </summary>
        /// <remarks>
        /// Three forms: the wildcard, a literal, and a field pattern over a
        /// built-in scalar, whose fields this tier reads as it reads the member
        /// access. A lowercase name at the top
        /// of an arm binds the subject (#1241, D16), which
        /// <see cref="EvalMatch"/> reads before this, with a child
        /// environment that holds the name. Every other form (a case, a
        /// comparison predicate) refuses with the form named, rather than
        /// being read as a catch-all and taking arms the emitted program does
        /// not, in the matching-too-often direction.
        /// </remarks>
        private bool PatternTakes(AstNode pattern, object subject, Dictionary<string, object> bindings)
        {
            // The wildcard is spelled as an identifier, so it is asked first —
            // and it is asked of the binder's owner, not by matching on `_`.
            if (ExpressionTypes.IsWildcard(pattern)) return true;

            if (pattern is LiteralExpr literal) return ValueEquals(subject, EvalLiteral(literal));

            // A case named alone, in the `Union.Variants.Case` spelling the
            // rewriter qualifies a pattern to, over a union value: whether the
            // value is that case, whatever it carries (#744). The test a
            // transition claim's arrow makes of a state with a payload.
            if (pattern is QualifiedIdentifierExpr { Parts: [.., var union, "Variants", var name] }
                && subject is VariantValue value)
            {
                return value.Union == union && value.Variant == name;
            }

            throw new InterpreterUnknownException(
                $"match arm pattern `{pattern.GetType().Name}`");
        }

        // A literal the host cannot read is a text this interpreter cannot
        // evaluate, never a defect: no operation ran. The seam reads the
        // exception TYPE, so the site that knows better says so here.
        private object EvalLiteral(LiteralExpr lit)
        {
            try
            {
                return lit.Kind switch
                {
                    LiteralKind.Integer or LiteralKind.Decimal => NumericLiteral(lit),
                    LiteralKind.Boolean => lit.RawValue is "true",
                    LiteralKind.String when _equivalence || _enclosing.Capabilities.Contains("Collation", StringComparer.Ordinal) => lit.RawValue,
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
            // An explicit alias call `WireId(i)` is its argument's value; the
            // landing it makes runs where the call node is evaluated.
            // In a check another module declares, a name is that module's:
            // an alias call is one where its scope names the same alias, and
            // a function answers the call only where that module declares it
            // (Codex P2 on #1286).
            var foreign = _analysis?.ForeignCheckOwner(call);
            if (_analysis is not null && call.Arguments.Count == 1 && _analysis.AliasCall(call.Target) is { } aliasCall
                && (foreign is null || _analysis.NamesAliasIn(call.Target, aliasCall.AliasType, foreign)))
                return Eval(call.Arguments[0], env);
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
            foreach (var capability in callee.Capabilities)
            {
                if (env.TryGetValue(capability, out var value)) callEnv[capability] = value;
            }
            // #499 — an inlined callee's preconditions gate its return the
            // same way the enclosing function's do: a rejected argument means
            // the whole evaluation rejects this sample.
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
                var v = interp.EvalCondition(check.Condition, callEnv, BranchSiteKind.Check);
                if (v is not bool vb)
                {
                    throw new InterpreterUnknownException(
                        $"check precondition on `{fn.Name}` did not evaluate to a boolean");
                }
                if (!vb) throw new SampleRejectedException(fn, check, callEnv);
            }
        }

        // Integer arithmetic is computed in unbounded BigInteger but then
        // range-checked against the runtime width (ADR-0009): a result the
        // generated `checked` code would throw on is a reachable overflow
        // defect, reported as a Failed counter-example rather than silently
        // treated as a true mathematical property. Fractional operations use Rational.
        [SuppressMessage("Performance", "CA1859",
            Justification = "Integer and Rational operands have distinct exact runtime representations.")]
        private static object Add(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba + bb);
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

        // Range-check an integer arithmetic result against the `long` every
        // `Integer` runs at (ADR-0009, ADR-0038).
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

/// <summary>
/// Control-flow signal for the sampler: evaluating a sampled input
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
/// Control-flow signal for the sampler: a `check … rejects`
/// precondition rejected the sampled input, so the function never returns for
/// it and the sample is skipped rather than evaluated (#499). It names the
/// check, so that <see cref="ConjectureSampler.EvaluateCall"/> can report a
/// callee's rejection as the call's own.
/// </summary>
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

    /// <summary>The function whose check rejected.</summary>
    public FunctionDecl Owner { get; }

    /// <summary>The check that rejected.</summary>
    public CheckClause Check { get; }

    /// <summary>The owner's parameter values at the rejection.</summary>
    public IReadOnlyDictionary<string, object> Arguments { get; }
}

/// <summary>
/// Control-flow signal for the sampler (R2.10, #751): a value landed at an
/// alias, failed one of its checks, and the running function's <c>rejects</c>
/// clause carries that rejection, so the call rejects and the sample is
/// skipped, as for a <c>check</c> precondition. At a row's own input the
/// function is never reached, and the sample is skipped too.
/// </summary>
internal sealed class LandingRejectedException : SampleRejectedException
{
    public LandingRejectedException(
        FunctionDecl owner, CheckedType type, CheckClause check, IReadOnlyDictionary<string, object> arguments)
        : base(owner, check, arguments, $"sample rejected by a landing at {type.Name}")
    {
        Type = type;
    }

    /// <summary>The alias, shape or entity whose check failed.</summary>
    public CheckedType Type { get; }
}

/// <summary>
/// A landing the running function neither carries nor handles failed its
/// alias's check (R2.10, #751): the host throws
/// <c>AliasValidationException</c> there, so the sample is a counter-example.
/// </summary>
internal sealed class LandingThrewException : Exception
{
    public LandingThrewException(CheckedType type, CheckClause check, object value)
        : base($"`{ConjectureSampler.Show(value)}` lands as a {type.Name} and fails `{TrulicExpressionFormatter.Format(check.Condition)}`, "
            + "and the function does not carry that rejection, so the host throws")
    {
        Type = type;
        Check = check;
    }

    /// <summary>The alias, shape or entity whose check failed.</summary>
    public CheckedType Type { get; }

    /// <summary>The check that failed.</summary>
    public CheckClause Check { get; }
}
