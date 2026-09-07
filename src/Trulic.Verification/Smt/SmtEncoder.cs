using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Encodes a Trulic <c>proof</c> body into a Z3 formula whose unsatisfiability
/// means the proof is discharged. The encoder is intentionally narrow on
/// day one: it covers linear arithmetic over <c>Integer</c> / <c>Decimal</c>,
/// boolean connectives, equality / ordering comparisons, member access (as
/// uninterpreted projections), conditional expressions, and call inlining
/// for in-module functions whose bodies survive the refusal predicate.
///
/// <para>The encoder assumes the refusal predicate has already cleared the
/// proof — division and rounded operators are not handled here and trigger
/// an <see cref="EncoderUnknownException"/> if encountered.</para>
///
/// <para>The unit of work is a single <c>proof</c> over a single enclosing
/// <see cref="FunctionDecl"/>. Each call constructs a fresh Z3
/// <see cref="Context"/>; callers dispose the result so native resources
/// are released even when the discharge throws.</para>
/// </summary>
internal sealed class SmtEncoder : IDisposable
{
    private readonly Context _ctx;
    private readonly FunctionDecl _function;
    private readonly ModuleDecl _module;
    private readonly Dictionary<string, FunctionDecl> _functionsByName;
    private readonly ModuleAnalysis _analysis;
    // The shared expression substrate owns the operator / projection /
    // `/ 1` short-circuit logic. SmtEncoder layers proof-only constructs
    // (call inlining, ReturnStatement unwrapping) on top via the fallback
    // hook so there is one canonical encoding path for the corpus both
    // tiers share.
    private readonly SmtExprEncoder _exprEncoder;

    // Preconditions of inlined callees, collected during expression encoding
    // (EncodeCall) and folded into the antecedent by DischargeInternal — the
    // same deferred-collection shape as SmtExprEncoder.DomainAxioms. Only
    // populated when every call in the closure is reached unconditionally
    // (see <see cref="_assumeCalleeChecks"/>).
    private readonly List<BoolExpr> _calleeCheckAssumptions = new();

    // Parallel to _calleeCheckAssumptions: the overflow-obligation index at which
    // each callee check becomes assumable — the count of obligations right AFTER
    // its own condition was encoded. A callee body obligation (index ≥ floor) is
    // guarded by the check; the check condition's own arithmetic (index < floor)
    // is not, so an overflow in the condition cannot vacuously excuse itself.
    private readonly List<int> _calleeCheckFloors = new();

    // Whether a callee's `check` precondition may be assumed as a global
    // antecedent. Sound only when every call in the enclosing function's
    // inlining closure is reached unconditionally — a call gated by a branch
    // has its precondition guaranteed only on that path, so assuming it
    // everywhere could mask a real counter-example in the sibling branch
    // (#499). Computed once per discharge, over the function's BODY. Each
    // expression the CLAIM writes — a row's inputs, a row's expected value,
    // the `where` clause — answers the same question for itself and encodes
    // under its own answer (#979), so this field carries the body's answer
    // and `EncodeClaimExpression` carries the claim's.
    private bool _assumeCalleeChecks;

    // How many times a callee carrying `check` clauses was inlined with its
    // preconditions NOT assumed. Read as a delta across one claim expression,
    // it says whether the straight-line answer for that expression actually
    // cost the claim a fact — which is what a failure message may state.
    private int _droppedCalleeChecks;

    // Runtime-width bounds (MIN_w ≤ x ≤ MAX_w) for every integer parameter /
    // forall binding. A parameter is already a valid `long`/`int` at runtime,
    // so an operation reading it back (`x - 0`) cannot overflow relative to it —
    // Z3 models it as unbounded ℤ and would otherwise report a spurious
    // overflow. These bounds are assumed ONLY for the defect-freedom discharge
    // (ADR-0009), never for the main goal, whose quantification stays over ℤ
    // (ADR-0008). Rebuilt per discharge.
    private readonly List<BoolExpr> _inputWidthBounds = new();

    // ADR-0029 host ranges for the timeline inputs. Unlike the width bounds
    // these are assumed on the GOAL side, and defect-freedom inherits them from
    // there — this list reaches the solver through `assumptions` alone, so
    // dropping that one line refuses every timeline proof rather than merely
    // widening the goal.
    //
    // The footing is the host type's REPRESENTATION, which is why this does not
    // reopen ADR-0008. No value of `DateOnly`, `TimeOnly`, `System.DateTime` or
    // `DateTimeOffset` lies outside the asserted range, and that fact alone
    // carries the bound. Every emitted member also normalizes an `Instant`
    // parameter with `ToUniversalTime()` on entry (ADR-0022), so the encoded
    // ticks are UTC ticks. An
    // out-of-width `Integer` THROWS and is therefore a reachable defect ADR-0008
    // reconciles; an out-of-range `Date` is a value the host cannot represent at
    // all, so a counter-example there disproves nothing.
    //
    // Asserted only on universally-quantified constants (parameters and `forall`
    // bindings), never on a derived term — a shifted instant is exactly what the
    // obligation side must still check. And no timeline literal is encoded, so
    // these constants are the only concrete anchors a timeline proof has.
    private readonly List<BoolExpr> _temporalDomainBounds = new();

    public SmtEncoder(FunctionDecl function, ModuleDecl module)
        : this(function, module, ModuleAnalysis.Build(module)) { }

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups. Called
    /// from <see cref="ProofConjectureDispatcher.Run"/>, which constructs
    /// the analysis once per module so the encoder doesn't rebuild it for
    /// every proof block.
    /// </summary>
    internal SmtEncoder(FunctionDecl function, ModuleDecl module, ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        _function = function;
        _module = module;
        _ctx = Z3ContextGate.Create(new Dictionary<string, string> { ["model"] = "true" });
        _functionsByName = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);
        _analysis = analysis;

        // Fallback handles the node forms the shared substrate doesn't
        // touch: call inlining (proof-only) and ReturnStatement unwrapping
        // for body inlining. The member-type resolver feeds the projection
        // encoder the declared field type so a member's range sort is sound
        // (#364) rather than guessed from the field name.
        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            analysis.MemberAliasChecks);
    }

    public Context Context => _ctx;

    /// <summary>
    /// Discharge attempt result. <see cref="Status"/> mirrors the four-state
    /// model used across the verification cluster. <see cref="Reason"/> is the
    /// failure classification for non-<c>Verified</c> outcomes (why the proof
    /// was disproven / could not be discharged); <see cref="Witness"/> is the
    /// structured counter-example on <see cref="DischargeStatus.Failed"/>,
    /// rendered by <see cref="WitnessPrettyPrinter"/> for the LSP / CLI failure
    /// surfaces. Both are null on <see cref="DischargeStatus.Verified"/>.
    /// </summary>
    public readonly record struct DischargeResult(
        DischargeStatus Status,
        string? Detail,
        VerificationFailureReason? Reason = null,
        WitnessModel? Witness = null);

    public enum DischargeStatus
    {
        Verified,
        Failed,
        Unverified,

        /// <summary>
        /// The claim holds over unbounded ℤ, but the engine could not establish
        /// <em>defect-freedom</em> over the quantified domain (ADR-0009): an
        /// integer arithmetic intermediate can overflow its runtime width, a
        /// divisor can be zero, or an index can fall out of bounds. Because the
        /// runtime <em>throws</em> on these, a <c>Verified</c> would over-claim,
        /// so the engine refuses with a bound-the-input hint. Carried downstream
        /// as <c>Refused</c> / TRULIC3016.
        /// </summary>
        Refused,
    }

    /// <summary>
    /// Attempt to discharge a single proof. Caller is responsible for having
    /// run <see cref="ProofRefusalPredicate"/> first; this method assumes the
    /// proof passed the refusal gate.
    /// </summary>
    public DischargeResult Discharge(ProofBlock proof)
    {
        ArgumentNullException.ThrowIfNull(proof);

        try
        {
            return DischargeInternal(proof);
        }
        catch (SlotObligationRefusalException ex)
        {
            // A written term cannot carry its slot's runtime-width obligation
            // (#838), so the ADR-0009 side-conditions of everything computed
            // from that slot are unrecorded rather than discharged. Refuse
            // instead of reporting the vacuous `Verified` that leaves.
            return new DischargeResult(DischargeStatus.Refused, ex.Message,
                VerificationFailureReason.DefectFreedomUnproven);
        }
        catch (EncoderOrderingRefusalException ex)
        {
            // A comparison this tier declines (#908). A widenable can't-yet, so
            // it carries `RefusedOperator`; the claim reaches no equality
            // position, which is what `EqualityInexpressible` is written for.
            return new DischargeResult(DischargeStatus.Refused, ex.Message,
                VerificationFailureReason.RefusedOperator);
        }
        catch (EncoderRefusalException ex)
        {
            // A deliberate decline, not a gap in the translator: the proof
            // reaches an equality position whose declared semantics (§3.7.5)
            // the encoder cannot express, so it Refuses with the reason rather
            // than discharging against an opaque sort (#367).
            return new DischargeResult(DischargeStatus.Refused, ex.Message,
                VerificationFailureReason.EqualityInexpressible);
        }
        catch (EncoderUnknownException ex)
        {
            return new DischargeResult(DischargeStatus.Unverified,
                $"encoder could not translate construct: {ex.Message}",
                VerificationFailureReason.EncoderError);
        }
        catch (Z3Exception ex)
        {
            return new DischargeResult(DischargeStatus.Unverified,
                $"Z3 reported error: {ex.Message}",
                VerificationFailureReason.EncoderError);
        }
    }

    private DischargeResult DischargeInternal(ProofBlock proof)
    {
        // Discharge may be called more than once on the same encoder; a
        // previous proof's callee assumptions must not leak into this one.
        // (The expression encoder's domain axioms are universally-true facts
        // and de-duplicated, so they carry over safely.)
        _calleeCheckAssumptions.Clear();
        _calleeCheckFloors.Clear();
        _droppedCalleeChecks = 0;
        _inputWidthBounds.Clear();
        _temporalDomainBounds.Clear();

        // Decide up front whether inlined callees' preconditions can be assumed
        // (sound only if every call in the closure is reached unconditionally).
        _assumeCalleeChecks = IsStraightLineClosure(_function, new HashSet<string>(StringComparer.Ordinal));

        var env = new Environment();

        foreach (var binding in proof.Bindings)
        {
            var resolvedType = ResolveBindingType(binding);
            if (resolvedType is null)
            {
                throw new EncoderUnknownException(
                    $"binding `{binding.Name}` has no resolvable type");
            }
            var sort = SortForType(resolvedType);
            var z3Const = _ctx.MkConst(_ctx.MkSymbol(binding.Name), sort);
            var bindWidth = BindIntoSlot(z3Const, resolvedType, binding.Name);
            // The width is the slot's obligation; the NAME is what the timeline
            // rules read (ADR-0029). `BindIntoSlot` owns the first and is the
            // only seeder of it, so the second is seeded beside the call.
            _exprEncoder.SeedBaseType(z3Const, _analysis.ResolveBaseTypeName(resolvedType.Name));
            AddInputWidthBound(z3Const, bindWidth);
            AddTemporalDomainBound(z3Const, resolvedType);
            env.Bind(binding.Name, z3Const);
        }

        // For every parameter of the enclosing function not already bound by
        // forall, introduce a fresh universally-quantified Z3 constant. The
        // body and assertion tuples then refer to a uniform name → Z3
        // constant table.
        foreach (var param in _function.Params)
        {
            if (env.Has(param.Name)) continue;
            var sort = SortForType(param.Type);
            var z3Const = _ctx.MkConst(_ctx.MkSymbol(param.Name), sort);
            var paramWidth = BindIntoSlot(z3Const, param.Type, param.Name);
            _exprEncoder.SeedBaseType(z3Const, _analysis.ResolveBaseTypeName(param.Type.Name));
            AddInputWidthBound(z3Const, paramWidth);
            AddTemporalDomainBound(z3Const, param.Type);
            env.Bind(param.Name, z3Const);
        }

        // Antecedents restrict the quantified domain to inputs the claim is
        // actually about. Everything gathered here is assumed true when the
        // goal is checked, so the proof holds iff the goal holds for every
        // input satisfying all of them.
        var assumptions = new List<BoolExpr>();
        // Goal side AND, through `DischargeDefectFreedom(assumptions, …)`,
        // defect-freedom side. One list, one place (ADR-0029).
        assumptions.AddRange(_temporalDomainBounds);

        if (proof.Where is not null)
        {
            // #979 — the `where` clause is part of the claim, and it may write a
            // branch of its own. Its callee checks reach the GLOBAL antecedent
            // below, so a branch here would restrict every row in the block.
            var encoded = EncodeClaimExpression(
                proof.Where, env, IsStraightLineClaim(proof.Where));
            if (encoded is not BoolExpr w)
            {
                throw new EncoderUnknownException("`where` clause did not encode as Boolean");
            }
            assumptions.Add(w);
        }

        // #458(b) — assume the refined-alias `check` constraints carried by
        // each forall binding / parameter type. `type Quantity: Integer check
        // value > 0` restricts `q: Quantity` to positive integers; the encoder
        // must assert `q > 0` or Z3 returns impossible counter-examples like
        // `q = -1` the type excludes.
        AssumeBindingAliasChecks(proof, env, assumptions);

        // Overflow obligations generated so far (encoding `where` and the alias
        // checks) are global-scope: they hold for every row, so they are
        // discharged under the global antecedent. Everything a row's encoding
        // adds beyond this mark is scoped to that row's preconditions (ADR-0009,
        // avoiding cross-row precondition leakage).
        var globalObEnd = _exprEncoder.OverflowObligations.Count;

        // Conjoin all assertion goals; the proof holds iff every row holds
        // under the universal envelope. Each row also carries its precondition
        // set and the obligation slice its encoding produced, for the
        // defect-freedom side-conditions.
        var rows = new List<RowEncoding>(proof.Assertions.Count);
        foreach (var assertion in proof.Assertions)
        {
            rows.Add(EncodeAssertion(assertion, env));
        }
        var goals = rows.Select(r => r.Goal).ToList();

        BoolExpr conjunction = goals.Count switch
        {
            0 => _ctx.MkTrue(),
            1 => goals[0],
            _ => _ctx.MkAnd(goals.ToArray()),
        };

        // #499 — inlined callees' preconditions from the `where` clause's own
        // calls. Assertion-row callee preconditions were consumed per row in
        // EncodeAssertionRow (a row's precondition must not restrict another
        // row's domain); anything left here was generated encoding `where`,
        // whose evaluation is a global antecedent already.
        assumptions.AddRange(_calleeCheckAssumptions);

        // #500 — domain axioms accumulated while encoding (e.g. `length >= 0`
        // for a `.length` projection encoded as an uninterpreted function) are
        // universally-true facts about the world, so they belong on the
        // assumption side. Gathered after goal encoding so projections in the
        // goals contribute their axioms too.
        assumptions.AddRange(_exprEncoder.DomainAxioms);

        BoolExpr fullGoal = assumptions.Count switch
        {
            0 => conjunction,
            1 => _ctx.MkImplies(assumptions[0], conjunction),
            _ => _ctx.MkImplies(_ctx.MkAnd(assumptions.ToArray()), conjunction),
        };

        // Even after the refusal predicate prunes non-linear / rounded
        // constructs, a pathological formula can drive Z3 into a long search.
        // The bound converts that into the UNKNOWN the switch below maps to
        // Unverified, instead of hanging compilation / CI.
        using var solver = SolverBounds.NewSolver(_ctx);
        solver.Assert(_ctx.MkNot(fullGoal));
        var status = solver.Check();

        return status switch
        {
            // The claim holds over ℤ — but `Verified` must also mean
            // defect-free (ADR-0009). Discharge the overflow side-conditions
            // before promising it; a reachable defect downgrades to Refused.
            Status.UNSATISFIABLE =>
                DischargeDefectFreedom(assumptions, rows, globalObEnd)
                    ?? new DischargeResult(DischargeStatus.Verified, null),
            Status.SATISFIABLE => BuildFailure(solver.Model, goals, rows, proof),
            // #482 — distinguish a transient resource/time abort (retriable)
            // from the solver genuinely being unable to decide the goal, and
            // carry Z3's own reason string so the two are visible downstream.
            _ => new DischargeResult(
                DischargeStatus.Unverified,
                $"solver returned unknown{SolverUnknown.Describe(solver.ReasonUnknown)}",
                SolverUnknown.Classify(solver.ReasonUnknown)),
        };
    }

    /// <summary>Per-row encoding: the goal, the row's assumed preconditions, and
    /// the half-open slice of <see cref="SmtExprEncoder.OverflowObligations"/>
    /// this row's encoding produced. <c>DroppedCalleeCheck</c> records that the
    /// row's own branch cost it a callee precondition it would otherwise carry,
    /// which a failure message states (#979).</summary>
    private readonly record struct RowEncoding(
        BoolExpr Goal, IReadOnlyList<DefectRegion> Regions, bool DroppedCalleeCheck);

    /// <summary>A half-open slice of the overflow obligations plus the antecedent
    /// under which that slice's expressions are actually <em>evaluated</em> at
    /// runtime (ADR-0009). An obligation must be discharged under its evaluation
    /// condition, NOT the row's reject-precondition: a check condition's own
    /// arithmetic is evaluated under the EARLIER checks only (assuming the check
    /// itself would let an unsatisfiable check vacuously excuse the overflow the
    /// runtime throws on), while the body runs only once every check passed.
    /// <para><see cref="Extra"/> holds always-on antecedents for the whole slice;
    /// <see cref="Gated"/> holds inlined-callee checks that guard only the
    /// obligations at or past their floor (the callee body), never the check
    /// condition's own arithmetic — the same vacuous-excuse guard, one level
    /// down.</para></summary>
    private readonly record struct DefectRegion(
        int Start, int End, IReadOnlyList<BoolExpr> Extra, IReadOnlyList<GatedCheck> Gated);

    /// <summary>A callee <c>check</c> assumed only for obligations at index ≥
    /// <see cref="Floor"/>.</summary>
    private readonly record struct GatedCheck(int Floor, BoolExpr Condition);

    // ADR-0009: a `Verified` quantified claim asserts the claim holds AND no
    // defect is reachable over the quantified domain. Overflow is the defect
    // the SMT tier's accept set can actually reach: `/` over Decimal is already
    // refused by ProofRefusalPredicate and integer indexing is not encoded, so
    // division-by-zero and out-of-bounds indexing have no encoded site here —
    // the conjecture sampler covers their executable side. For each integer
    // `+ - *` (or unary `-`) intermediate, prove MIN ≤ term ≤ MAX under the
    // obligation's runtime width and evaluation condition; a reachable violation
    // (SAT) or an undecidable bound (unknown) refuses with a bound-the-input
    // hint rather than silently passing.
    private DischargeResult? DischargeDefectFreedom(
        IReadOnlyList<BoolExpr> globalAssumptions,
        IReadOnlyList<RowEncoding> rows,
        int globalObEnd)
    {
        if (_exprEncoder.OverflowObligations.Count == 0) return null;

        // Base antecedent for every scope: the global assumptions plus the
        // runtime-width bounds on the inputs (a parameter is a valid long/int,
        // so reading it back cannot overflow — Z3 needs telling).
        var baseAssumptions = new List<BoolExpr>(globalAssumptions);
        baseAssumptions.AddRange(_inputWidthBounds);

        var noGated = System.Array.Empty<GatedCheck>();
        var globalScope = CheckOverflowSlice(0, globalObEnd, baseAssumptions, noGated);
        if (globalScope is not null) return globalScope;

        foreach (var row in rows)
        {
            foreach (var region in row.Regions)
            {
                var antecedent = new List<BoolExpr>(baseAssumptions);
                antecedent.AddRange(region.Extra);
                var rowScope = CheckOverflowSlice(region.Start, region.End, antecedent, region.Gated);
                if (rowScope is not null) return rowScope;
            }
        }
        return null;
    }

    // Assume MIN_w ≤ const ≤ MAX_w for an integer input, so the defect-freedom
    // discharge models it as a valid runtime value rather than an unbounded ℤ.
    private void AddInputWidthBound(Expr z3Const, SmtExprEncoder.IntWidth width)
    {
        if (z3Const is not IntExpr intConst) return;
        var (min, max, _) = BoundsFor(SmtExprEncoder.RangeFor(width));
        _inputWidthBounds.Add(_ctx.MkGe(intConst, min));
        _inputWidthBounds.Add(_ctx.MkLe(intConst, max));
    }

    // Assume the timeline domain of a temporal input (ADR-0029). The discharge
    // then models a `Date` as a real day number rather than an unbounded
    // integer. Without it a difference of two dates reads as an overflow no run
    // can reach, and a claim true of every `Date` fails on a day number ten
    // thousand years before `DateOnly.MinValue`.
    private void AddTemporalDomainBound(Expr z3Const, TypeRef typeRef)
    {
        if (z3Const is not IntExpr intConst) return;
        var baseName = _analysis.ResolveBaseTypeName(typeRef.Name);
        if (SmtTypeMapping.TemporalDomain(baseName) is not { } domain) return;
        _temporalDomainBounds.Add(_ctx.MkGe(intConst, (IntExpr)_ctx.MkInt(domain.Min)));
        _temporalDomainBounds.Add(_ctx.MkLe(intConst, (IntExpr)_ctx.MkInt(domain.Max)));
    }

    private DischargeResult? CheckOverflowSlice(
        int start, int end, List<BoolExpr> antecedent, IReadOnlyList<GatedCheck> gated)
    {
        if (start >= end) return null;
        var obligations = _exprEncoder.OverflowObligations;

        using var solver = SolverBounds.NewSolver(_ctx);
        if (antecedent.Count > 0) solver.Assert(_ctx.MkAnd(antecedent.ToArray()));

        // Per-scope dedup: identical terms reached under the same antecedent
        // check once. Keyed by the hash-consed Z3 AST id (stable, allocation-
        // free) plus the width. Dedup is deliberately NOT shared across scopes
        // so a sibling row's precondition can't excuse this term. Gated callee
        // checks are monotonic in the obligation index (a check joins at its
        // floor and never leaves), so the first — least-assumed — check of a
        // repeated term is the strictest; keeping it is sound.
        // The path guard is part of the key: the same term reached under two
        // different `if`-branch paths is a distinct obligation (one branch may
        // overflow where the other cannot), so it must not be deduped away.
        var seen = new HashSet<(SmtExprEncoder.RuntimeRange Range, uint TermId, uint GuardId)>();
        for (int i = start; i < end; i++)
        {
            var ob = obligations[i];
            var guardId = ob.PathGuard is null ? 0u : ob.PathGuard.Id;
            if (!seen.Add((ob.Range, ob.Term.Id, guardId))) continue;

            var (min, max, rangeName) = BoundsFor(ob.Range);
            var violation = _ctx.MkOr(_ctx.MkLt(ob.Term, min), _ctx.MkGt(ob.Term, max));

            solver.Push();
            // A callee check guards this obligation only once its own condition
            // is fully encoded (index ≥ floor) — so it constrains the callee body
            // without excusing an overflow in the check condition itself.
            foreach (var g in gated)
                if (i >= g.Floor) solver.Assert(g.Condition);
            // The term is only evaluated at runtime when its `if`-branch path
            // holds; assume that path so an unreachable branch's overflow is
            // discharged vacuously (composes with the region antecedent above —
            // the path guards reachability, the antecedent the row precondition).
            if (ob.PathGuard is not null) solver.Assert(ob.PathGuard);
            solver.Assert(violation);
            var s = solver.Check();
            solver.Pop();

            if (s == Status.SATISFIABLE)
            {
                return DefectRefusal(
                    $"arithmetic overflow is reachable — a `+`/`-`/`*` intermediate can exceed the {rangeName} range over the quantified domain");
            }
            if (s != Status.UNSATISFIABLE)
            {
                return DefectRefusal(
                    $"defect-freedom could not be established — the solver could not bound an intermediate to the {rangeName} range");
            }
        }
        return null;
    }

    private (IntExpr Min, IntExpr Max, string Name) BoundsFor(SmtExprEncoder.RuntimeRange range) =>
        ((IntExpr)_ctx.MkInt(range.Min), (IntExpr)_ctx.MkInt(range.Max), range.Name);

    private static DischargeResult DefectRefusal(string detail) =>
        new(DischargeStatus.Refused,
            detail + "; bound the input with a `where` clause on the proof or a `check` precondition so `Verified` can promise defect-freedom (ADR-0009)",
            VerificationFailureReason.DefectFreedomUnproven);

    // Build the Failed result from a SAT model: name the disproven assertion
    // row and attach the structured counter-example so WitnessPrettyPrinter
    // renders it on the LSP / CLI surfaces.
    private static DischargeResult BuildFailure(
        Model model,
        IReadOnlyList<BoolExpr> goals,
        IReadOnlyList<RowEncoding> rows,
        ProofBlock proof)
    {
        var bindings = ExtractBindings(model);
        var (rowIndex, rowLine) = FindFailingRow(model, goals, proof);
        var rowLabel = rowIndex >= 0
            ? $"assertion row {rowIndex + 1} (line {rowLine})"
            : "assertion";

        // The counter-example is real for the row as written, and the row's own
        // branch is why the callee's precondition is not excluding it. Say so:
        // the reference states the rule, and this is where the author meets it.
        var dropped = rowIndex >= 0 && rows[rowIndex].DroppedCalleeCheck
            ? " (the row's branch drops the callee precondition)"
            : string.Empty;

        // Cap once and render both the detail string and the structured witness
        // from the same bounded slice, so a wide model (many projections) can't
        // flood a diagnostic or LSP payload. Truncation is made visible on both
        // surfaces rather than silently dropping a binding (#424).
        var shown = bindings.Take(MaxModelBindings).ToList();
        var omitted = bindings.Count - shown.Count;

        string detail;
        if (bindings.Count == 0)
        {
            // The claim is false for every input (the model assigns nothing);
            // naming the row is the only locator we can offer.
            detail = $"{rowLabel} is falsifiable — counter-example (no named witnesses){dropped}";
        }
        else
        {
            var joined = string.Join(", ", shown.Select(b => $"{b.Name} = {b.Value}"));
            var tail = omitted == 0
                ? string.Empty
                : $" … and {omitted} more binding{(omitted == 1 ? "" : "s")}";
            detail = $"{rowLabel} is falsifiable — counter-example: {joined}{tail}{dropped}";
        }

        return new DischargeResult(
            DischargeStatus.Failed, detail,
            VerificationFailureReason.ProofDisproven,
            BuildWitness(shown, omitted));
    }

    // The failing row is the first goal the model falsifies. Each goal is a
    // row's `precondition => comparison`, so a row whose own precondition the
    // model violates evaluates true (vacuous) and is correctly skipped — the
    // reported row is one whose comparison actually fails.
    private static (int Index, int Line) FindFailingRow(
        Model model, IReadOnlyList<BoolExpr> goals, ProofBlock proof)
    {
        for (int i = 0; i < goals.Count; i++)
        {
            if (model.Eval(goals[i], true) is BoolExpr b && b.IsFalse)
                return (i, proof.Assertions[i].Location.Line);
        }
        return (-1, 0);
    }

    // Encode each check condition against the given environment and append it
    // to the assumption set. A check that fails to encode as Boolean surfaces
    // as the usual EncoderUnknownException, which the discharge caller maps to
    // Unverified — the refusal predicate already screens out the non-exact and
    // out-of-module constructs a precondition might contain.
    private void AssumeChecks(
        IReadOnlyList<CheckClause> checks, Environment env, List<BoolExpr> assumptions,
        List<int>? floors = null)
    {
        foreach (var check in checks)
        {
            var encoded = Encode(check.Condition, env);
            if (encoded is not BoolExpr b)
            {
                throw new EncoderUnknownException(
                    "`check` precondition did not encode as Boolean");
            }
            assumptions.Add(b);
            // Floor = obligation count AFTER this condition's arithmetic, so the
            // check guards everything encoded later (later checks, the body) but
            // not its own condition.
            floors?.Add(_exprEncoder.OverflowObligations.Count);
        }
    }

    // For every forall binding / parameter whose declared type is a refined
    // alias, assert the alias chain's inherited `check` clauses (each expressed
    // against a `value` binding) against that binding's Z3 const. #458(b).
    private void AssumeBindingAliasChecks(
        ProofBlock proof, Environment env, List<BoolExpr> assumptions)
    {
        void AssumeFor(string name, string? typeName)
        {
            if (typeName is null) return;
            if (!env.TryGet(name, out var z3Const)) return;
            var aliasEnv = new Environment();
            aliasEnv.Bind("value", z3Const);
            AssumeChecks(_analysis.CollectInheritedChecks(typeName), aliasEnv, assumptions);
        }

        foreach (var binding in proof.Bindings)
        {
            AssumeFor(binding.Name, ResolveBindingType(binding)?.Name);
        }
        // Parameters not shadowed by a forall binding contribute their alias
        // checks too — a proof may reference a bare parameter directly.
        foreach (var param in _function.Params)
        {
            if (proof.Bindings.Any(b => b.Name == param.Name)) continue;
            AssumeFor(param.Name, param.Type.Name);
        }
    }

    // #979 — the body's shape is not the row's. A row writes its own
    // expression, and a call under a branch there is reached on one side only,
    // so the callee's `check` is a fact about that side and not about the row.
    // The row answers the straight-line question for itself, and the answer
    // governs the spans the ROW wrote — its inputs and its expected value.
    // The enclosing function's `check` conditions and its body are code the row
    // did not write: they are reached whichever way the row branches, so they
    // keep the body's answer. A drop is scoped to one row; a sibling row in the
    // same block is untouched.
    private RowEncoding EncodeAssertion(VerifyAssertion assertion, Environment env) =>
        EncodeAssertionRow(assertion, env, _assumeCalleeChecks && IsStraightLineRow(assertion));

    // A row is straight-line when neither its inputs nor its expected value
    // reaches a branch — the same test the body takes, over the expressions the
    // row itself writes. `NoBranch` walks a call into the callee it names, so a
    // row that calls a branching function loses the assumption too.
    private bool IsStraightLineRow(VerifyAssertion assertion)
    {
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in assertion.Inputs)
        {
            if (!NoBranch(input, visiting)) return false;
        }
        return NoBranch(assertion.Expected.EqualityValue, visiting);
    }

    private bool IsStraightLineClaim(AstNode? expression) =>
        NoBranch(expression, new HashSet<string>(StringComparer.Ordinal));

    // Encode one expression the CLAIM wrote, under that expression's own
    // straight-line answer rather than the enclosing function's. The field is
    // restored on the way out, so the next span asks its own question.
    private Expr EncodeClaimExpression(
        AstNode node, Environment env, bool assumeCalleeChecks, string? expectedBaseType = null)
    {
        var enclosingAssume = _assumeCalleeChecks;
        _assumeCalleeChecks = assumeCalleeChecks;
        try
        {
            return Encode(node, env, expectedBaseType);
        }
        finally
        {
            _assumeCalleeChecks = enclosingAssume;
        }
    }

    private RowEncoding EncodeAssertionRow(
        VerifyAssertion assertion, Environment env, bool rowAssume)
    {
        // The implicit LHS is `EnclosingFunction(tuple)`. We inline the
        // function's body with each parameter substituted by the
        // corresponding tuple expression.
        var paramCount = _function.Params.Count;
        if (assertion.Inputs.Count != paramCount)
        {
            throw new EncoderUnknownException(
                $"assertion tuple has {assertion.Inputs.Count} input(s) but function expects {paramCount}");
        }

        var regions = new List<DefectRegion>();
        var empty = System.Array.Empty<BoolExpr>();
        var emptyGated = System.Array.Empty<GatedCheck>();

        var calleeMark = _calleeCheckAssumptions.Count;
        var dropMark = _droppedCalleeChecks;

        // Tuple inputs are the arguments — evaluated before any check, so their
        // arithmetic is checked under the global antecedent only. Encoded in the
        // proof's `env` (bare `n` resolves to its forall const); the body is then
        // inlined in a FRESH environment of only the function's own parameters
        // (lexical scoping).
        var tupleStart = _exprEncoder.OverflowObligations.Count;
        var callEnv = new Environment();
        for (int i = 0; i < paramCount; i++)
        {
            var inputSlot = _analysis.ResolveBaseTypeName(_function.Params[i].Type.Name);
            var inputExpr = EncodeClaimExpression(assertion.Inputs[i], env, rowAssume, inputSlot);
            // The body computes with the parameter as its DECLARED type, so seed
            // that width onto the bound argument (ADR-0009). Without this a literal
            // row input like `(2147483647)` for an `Int32` param stays Unset →
            // 64-bit, and `n + 1` in the body misses the Int32 overflow the
            // generated `checked int` throws on — a false Verified.
            // The SLOT owns the host range, and a row may write any expression
            // into it. A `verify` row is emitted, so Roslyn rejects a row that
            // fills a `long` slot with a `DateTimeOffset`. A `proof` row is
            // never emitted, and the analyzer does not type-check it either. So
            // a proof could put an `Instant` binding in an `Integer` slot, and
            // the body then computed with a term carrying the `Instant` host
            // range, a false `Verified` (ADR-0029).
            RefuseSlotMismatch(inputExpr, _function.Params[i], $"row input {i + 1}");
            BindIntoSlot(inputExpr, _function.Params[i].Type, _function.Params[i].Name);
            callEnv.Bind(_function.Params[i].Name, inputExpr);
        }
        regions.Add(new DefectRegion(tupleStart, _exprEncoder.OverflowObligations.Count, empty, emptyGated));

        // #499 — the enclosing function's `check … rejects` preconditions are
        // assumed as the row's antecedent for THIS row's inputs (encoded in
        // callEnv). But each check's OWN arithmetic is evaluated at runtime, so
        // its overflow obligations are checked under the EARLIER checks only —
        // not under itself (an unsatisfiable check would vacuously excuse the
        // overflow the runtime throws on) and not under later checks. The
        // refusal predicate already screened these conditions.
        var rowPreconditions = new List<BoolExpr>();
        foreach (var check in _function.Checks)
        {
            var earlier = new List<BoolExpr>(rowPreconditions);
            var cStart = _exprEncoder.OverflowObligations.Count;
            var encoded = Encode(check.Condition, callEnv);
            if (encoded is not BoolExpr b)
            {
                throw new EncoderUnknownException("`check` precondition did not encode as Boolean");
            }
            regions.Add(new DefectRegion(cStart, _exprEncoder.OverflowObligations.Count, earlier, emptyGated));
            rowPreconditions.Add(b);
        }

        // The body runs only when every check passed, so its arithmetic is
        // checked under all the function's checks. Inlined callees' preconditions
        // are assumed too — a callee body only runs for arguments its own checks
        // admit — but as GATED assumptions: each guards only the obligations at or
        // past its floor (the callee body), never its own condition's arithmetic,
        // so a callee `check` cannot vacuously excuse an overflow in the check
        // itself (the R2 guard, one level down).
        var bodyAntecedent = new List<BoolExpr>(rowPreconditions);
        var bodyStart = _exprEncoder.OverflowObligations.Count;
        var lhsValue = EncodeFunctionBody(_function, callEnv);
        var bodyGated = new List<GatedCheck>();
        for (int i = calleeMark; i < _calleeCheckAssumptions.Count; i++)
            bodyGated.Add(new GatedCheck(_calleeCheckFloors[i], _calleeCheckAssumptions[i]));
        regions.Add(new DefectRegion(
            bodyStart, _exprEncoder.OverflowObligations.Count, bodyAntecedent, bodyGated));

        var expectation = assertion.Expected;
        if (expectation.RejectsValue is not null)
        {
            // The day-one encoder does not represent the partiality of
            // rejecting functions; treat such assertions as undischarged.
            throw new EncoderUnknownException("`rejects` expectations are not yet encoded by the SMT tier");
        }
        if (expectation.EqualityValue is null)
        {
            throw new EncoderUnknownException("expectation has no comparable value");
        }

        var rhsStart = _exprEncoder.OverflowObligations.Count;
        var rhsValue = EncodeClaimExpression(
            expectation.EqualityValue, env, rowAssume,
            _analysis.ResolveBaseTypeName(_function.ReturnType.Name));
        regions.Add(new DefectRegion(rhsStart, _exprEncoder.OverflowObligations.Count, empty, emptyGated));

        // Fold this row's callee preconditions into the row GOAL (not the defect
        // antecedents) and drop them — and their parallel floors — from the
        // global lists so they don't leak into a sibling row or the where clause.
        if (_calleeCheckAssumptions.Count > calleeMark)
        {
            rowPreconditions.AddRange(
                _calleeCheckAssumptions.GetRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark));
            _calleeCheckAssumptions.RemoveRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark);
            _calleeCheckFloors.RemoveRange(calleeMark, _calleeCheckFloors.Count - calleeMark);
        }

        var comparison = BuildComparison(lhsValue, rhsValue, expectation.ComparisonOp);
        var goal = rowPreconditions.Count switch
        {
            0 => comparison,
            1 => _ctx.MkImplies(rowPreconditions[0], comparison),
            _ => _ctx.MkImplies(_ctx.MkAnd(rowPreconditions.ToArray()), comparison),
        };
        // The body and the enclosing checks encoded under the body's answer, so
        // a drop counted across this row is the ROW's branch and nothing else —
        // and only when the row had a fact to lose.
        var droppedCalleeCheck =
            _assumeCalleeChecks && !rowAssume && _droppedCalleeChecks > dropMark;
        return new RowEncoding(goal, regions, droppedCalleeCheck);
    }

    // A parameter SLOT owns its type, and the caller may write any expression
    // into it. A `verify` row is emitted, so Roslyn rejects a row that fills a
    // `long` slot with a `DateTimeOffset`. A `proof` row, a `where` clause and
    // a call inside either are never emitted, and the analyzer does not
    // type-check them. So the encoder states the rule for every slot it binds
    // (ADR-0029).
    //
    // The test is the NAME, because the consumers read the name.
    // `ClassifyTemporalArithmetic` denotes a value on a scale for `Instant`
    // and `Duration` only. A `DateTime` written into an `Instant` slot kept its
    // own name and found no scale row, so the obligation fell back to `Int64`
    // and an overflowing shift reported `Verified`. The two RANGES are equal,
    // so a rule keyed on the range passed it.
    //
    // Two ways to fail. The written value names a DIFFERENT timeline type. Or
    // it carries no name the encoder can read, and a timeline slot takes a
    // value it can read as that type — no timeline literal encodes, so an
    // untyped input is a plain integer term.
    //
    // Refusing, rather than seeding the slot's type onto the term. `SeedBaseType`
    // keys on the hash-consed `Expr.Id`, so seeding here would retype that term
    // everywhere else it appears, and a correct sibling row would then refuse
    // with a reason that is false of it.
    // So every value written into a timeline slot has to arrive already carrying
    // its name. A time literal does: `SmtExprEncoder.EncodeStringLiteral` gives
    // its count a constant named for the (type, count) pair, which can carry a
    // tag where the hash-consed numeral could not. A term with no name at all is
    // one this encoder cannot place on a timeline, and it refuses.
    // `AWrittenTypeThatIsNotTheSlots_StillRefuses` holds that line.
    private void RefuseSlotMismatch(Expr written, ParamDecl slot, string what) =>
        RefuseSlotMismatch(written, slot.Type, $"parameter `{slot.Name}`", what);

    private void RefuseSlotMismatch(
        Expr written, TypeRef slotType, string slotDescription, string what)
    {
        var slotBase = _analysis.ResolveBaseTypeName(slotType.Name);
        var slotIsTimeline = SmtTypeMapping.IsTimelineName(slotBase);
        var writtenBase = _exprEncoder.BaseTypeOf(written);

        if (writtenBase is not null
            && !string.Equals(slotBase, writtenBase, StringComparison.Ordinal)
            && (slotIsTimeline || SmtTypeMapping.IsTimelineName(writtenBase)))
        {
            throw new EncoderRefusalException(
                $"{what} is a `{writtenBase}`, and {slotDescription} is a "
                + $"`{slotBase}`. One of the two is on the timeline, so the names "
                + "must be equal");
        }

        if (slotIsTimeline && writtenBase is null)
        {
            throw new EncoderRefusalException(
                $"{what} carries no type the encoder can read, and {slotDescription} "
                + $"is a `{slotBase}`. A `{slotBase}` slot takes a value "
                + $"the encoder can read as a `{slotBase}`");
        }

    }

    private BoolExpr BuildComparison(Expr lhs, Expr rhs, string op)
    {
        // Row expectations compare through the same declared-equality expansion
        // as an in-body `==` (#367), so a proof row asserting an entity result
        // means identity equality, not sameness of an opaque sort element.
        // The row's left side is the enclosing function's result, so its
        // declared type is known here and never has to be guessed from a sort.
        var rowType = _analysis.ResolveBaseTypeName(_function.ReturnType.Name);
        // The row's left side is the function RESULT, so its declared type is
        // known here and is the right source. A term tag is not: ordinary
        // `Integer` arithmetic in the body leaves no tag, and reading one let
        // `(n, q) >= q` compare an `Integer` result against an `Instant`.
        // Every operator runs it, `==` and `!=` included — those two returned
        // before the test, and `Equate` expands ONE declared type over both
        // sides rather than comparing the two.
        SmtExprEncoder.SharedBaseType(op, rowType, _exprEncoder.BaseTypeOf(rhs));
        if (op == "==") return _exprEncoder.Equate(lhs, rhs, rowType);
        if (op == "!=") return _ctx.MkNot(_exprEncoder.Equate(lhs, rhs, rowType));

        var (la, ra) = _exprEncoder.OrderableOperands(op, lhs, rhs);

        return op switch
        {
            "<" => _ctx.MkLt(la, ra),
            "<=" => _ctx.MkLe(la, ra),
            ">" => _ctx.MkGt(la, ra),
            ">=" => _ctx.MkGe(la, ra),
            _ => throw new EncoderUnknownException($"unsupported comparison `{op}`"),
        };
    }

    /// <summary>
    /// The inlined body, with the function's DECLARED return type threaded into
    /// every position that produces its result. A time literal carries no type
    /// of its own, so `pure Zero(): Duration { return "PT0S"; }` had nothing
    /// naming the literal's unit and refused — the same literal a row slot and
    /// an argument slot both encode (#828). The return is a slot, and a slot the
    /// declaration types (#836); this is the one call site that answers for
    /// both the inlined callee and the proved function's own body.
    /// </summary>
    private Expr EncodeFunctionBody(FunctionDecl fn, Environment env)
    {
        if (fn.Body is null)
        {
            throw new EncoderUnknownException($"function `{fn.Name}` has no body to inline");
        }
        return EncodeBlock(fn.Body, env, _analysis.ResolveBaseTypeName(fn.ReturnType.Name));
    }

    private Expr EncodeBlock(Block block, Environment env, string? resultBaseType = null)
    {
        var localEnv = env.Fork();
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case LetStatement let:
                    // A `let` names its own slot when it is annotated, the same
                    // way a parameter does.
                    localEnv.Bind(
                        let.Name,
                        Encode(
                            let.Value,
                            localEnv,
                            let.TypeAnnotation is { } annotated
                                ? _analysis.ResolveBaseTypeName(annotated.Name)
                                : null));
                    break;
                case ReturnStatement ret:
                    return Encode(ret.Value, localEnv, resultBaseType);
                case IfStatement ifs:
                    // Day-one encoder treats an if-statement at body level
                    // as a value-producing if-then-else, by requiring both
                    // branches to be Block expressions whose tail value is
                    // returned.
                    // Condition first (outside the branch guards), so its own
                    // arithmetic is not guarded by itself.
                    var cond = Encode(ifs.Condition, localEnv);
                    if (cond is not BoolExpr bcond)
                    {
                        throw new EncoderUnknownException("if condition is not Boolean");
                    }
                    if (ifs.ElseBlock is null)
                        throw new EncoderUnknownException("if without else cannot be encoded");
                    // Guard each branch's overflow obligations by its reachability
                    // condition so an unreachable branch's arithmetic can't refuse a
                    // real proof (ADR-0009); mirrors EncodeIfExpr.
                    _exprEncoder.PushPathGuard(bcond);
                    Expr thenE;
                    try { thenE = EncodeBlock(ifs.ThenBlock, localEnv, resultBaseType); }
                    finally { _exprEncoder.PopPathGuard(); }

                    _exprEncoder.PushPathGuard((BoolExpr)_ctx.MkNot(bcond));
                    Expr elseE;
                    try { elseE = EncodeBlock(ifs.ElseBlock, localEnv, resultBaseType); }
                    finally { _exprEncoder.PopPathGuard(); }

                    // Propagate the branches' integer width to the ITE result so
                    // arithmetic on it is checked at the right width (ADR-0009).
                    return _exprEncoder.Ite(bcond, thenE, elseE);
                default:
                    // Other statement kinds (reject, emit, expr) are
                    // out-of-day-one and produce an unknown.
                    throw new EncoderUnknownException($"statement form `{stmt.GetType().Name}` is not encoded");
            }
        }

        if (block.TrailingExpr is null)
        {
            throw new EncoderUnknownException("block has no trailing expression and no return");
        }
        return Encode(block.TrailingExpr, localEnv, resultBaseType);
    }

    private Expr Encode(AstNode node, Environment env, string? expectedBaseType = null)
    {
        // All expression encoding flows through the shared substrate. Proof-
        // only constructs (CallExpr inlining, ReturnStatement unwrapping)
        // come back through EncodeProofOnlyNode via the fallback hook.
        return _exprEncoder.Encode(node, env.Table, expectedBaseType);
    }

    /// <summary>
    /// Fallback invoked by <see cref="SmtExprEncoder"/> for node forms the
    /// shared substrate doesn't recognise. Proof discharge uses this to
    /// add call inlining and ReturnStatement unwrapping without forking
    /// the operator layer.
    /// </summary>
    private Expr EncodeProofOnlyNode(AstNode node, IReadOnlyDictionary<string, Expr> envTable)
    {
        // Recover the typed environment so the encoder can spawn child
        // frames with the same lexical-scope contract.
        var env = Environment.Wrap(envTable);
        return node switch
        {
            CallExpr call => EncodeCall(call, env),
            ReturnStatement ret => Encode(ret.Value, env),
            RoundedDivisionExpr rd => EncodeExactIntegerDivision(rd, env),
            _ => throw new EncoderUnknownException(
                $"expression form `{node.GetType().Name}` is not encoded"),
        };
    }

    /// <summary>
    /// Exact whole-number division (#807). Z3's <c>Int</c> theory carries a
    /// <c>div</c> that rounds toward negative infinity for a POSITIVE divisor.
    /// That is what <c>rounded Floor to 0</c> computes at run time.
    /// <para>
    /// The shape comes from <see cref="ExactIntegerDivision"/>, the same owner
    /// the refusal predicate reads. Both halves of the soundness argument are
    /// re-checked here rather than trusted: the shape, and an integer-SORTED
    /// left operand. A Decimal operand encodes to a Real. So the sort test
    /// alone keeps a Real division out, whatever the gate lets through.
    /// </para>
    /// </summary>
    private ArithExpr EncodeExactIntegerDivision(RoundedDivisionExpr rd, Environment env)
    {
        if (!ExactIntegerDivision.HasExactShape(rd))
        {
            throw new EncoderUnknownException(
                $"`rounded {rd.RoundingMode} to {rd.DecimalPlaces}` is not encoded");
        }
        if (Encode(rd.Left, env) is not IntExpr dividend)
        {
            throw new EncoderUnknownException(
                "`rounded Floor to 0` is encoded over whole numbers only");
        }
        return _ctx.MkDiv(dividend, (IntExpr)_ctx.MkInt(ExactIntegerDivision.PositiveDivisor(rd.Right)!.Value));
    }

    /// <summary>
    /// The collection and string members, under the sequence sort a `List`
    /// encodes to (#729, ADR-0028).
    /// <para>
    /// Two outcomes, and the difference is the point. `length`, `take` and
    /// `drop` DISCHARGE: Z3's sequence theory carries length and slicing, and
    /// SMT-LIB's `seq.extract` clamps exactly as Trulic documents these members
    /// to. Everything else REFUSES — a refusal is warning-level and leaves the
    /// claim honestly undecided, where letting it fall through to the unknown
    /// path reports undischarged and fails the build on a correct program.
    /// </para>
    /// <para>
    /// The refusals are named one by one rather than caught by a default,
    /// because a member added later must land on a deliberate answer instead of
    /// inheriting whichever of the two happens to be the fallback.
    /// </para>
    /// </summary>
    private Expr EncodeMemberIntrinsic(
        MemberAccessExpr member, IReadOnlyList<AstNode> arguments, Environment env)
    {
        switch (member.MemberName)
        {
            // `seq.len` is a mathematical integer with no upper bound, so a
            // length is an UNBOUNDED intermediate. Comparing two lengths is
            // free; doing arithmetic on one meets ADR-0009's Int64-range
            // obligation and refuses until the proof bounds it with a `where`
            // clause or a `check` precondition. That is the existing mechanism
            // for any unbounded intermediate, not a rule this member invents —
            // it is worth naming here only because `length` is the first place
            // most adopters will meet it.
            case "length" when arguments.Count == 0:
                return _ctx.MkLength(AsSequence(member.Object, env, "length"));

            // `seq.extract(s, 0, n)` is empty for a non-positive n and the whole
            // sequence for an n past the length — the clamp §3.13 promises, so
            // no guard is needed on this side.
            case "take" when arguments.Count == 1:
                return _ctx.MkExtract(
                    AsSequence(member.Object, env, "take"),
                    _ctx.MkInt(0),
                    AsInteger(arguments[0], env, "take"));

            // `drop` needs one: a non-positive count must keep the WHOLE list,
            // and `seq.extract` at a negative offset yields the empty sequence.
            case "drop" when arguments.Count == 1:
            {
                var seq = AsSequence(member.Object, env, "drop");
                var count = AsInteger(arguments[0], env, "drop");
                var remaining = (IntExpr)_ctx.MkSub(_ctx.MkLength(seq), count);
                var rest = _ctx.MkExtract(seq, count, remaining);
                return _ctx.MkITE(_ctx.MkLe(count, _ctx.MkInt(0)), seq, rest);
            }

            // The one time member that is linear integer arithmetic (#796,
            // ADR-0029). A `Date` encodes as a day number. So the count of
            // days between two of them is their difference. It carries no
            // overflow obligation. A day number runs from year 1 to year 9999.
            // No difference of two of them leaves the `Int64` range.
            case "daysUntil" when arguments.Count == 1:
                return _ctx.MkSub(
                    AsInteger(arguments[0], env, "daysUntil"),
                    AsInteger(member.Object, env, "daysUntil"));

            // The members Z3 cannot model, read off the ONE table the
            // projection encoder consults. Kept in a single place because the
            // two spellings of a zero-argument member arrive at different
            // sites, and a member that refused on only one of them let Z3
            // answer a claim the encoder cannot model.
            case string refusing when SmtExprEncoder.RefusalReasonFor(refusing) is { } reason:
                throw new EncoderRefusalException($"`{refusing}` is refused: {reason}");

            default:
                throw new EncoderUnknownException(
                    $"member call `{member.MemberName}` is not encoded");
        }
    }

    /// <summary>The receiver as a Z3 sequence, or a refusal naming the member
    /// that wanted one. A receiver that is not sequence-sorted is not a list.</summary>
    private SeqExpr AsSequence(AstNode receiver, Environment env, string member) =>
        Encode(receiver, env) is { Sort: SeqSort } encoded
            ? (SeqExpr)encoded
            : throw new EncoderRefusalException(
            $"`{member}` is refused: its receiver does not encode as a sequence, so the "
            + "sequence theory this member is discharged under does not apply");

    private IntExpr AsInteger(AstNode argument, Environment env, string member) =>
        Encode(argument, env) as IntExpr
        ?? throw new EncoderRefusalException(
            $"`{member}` is refused: its count does not encode as an integer");

    private Expr EncodeCall(CallExpr call, Environment env)
    {
        // A member intrinsic (`xs.take(n)`) reaches here with a member-access
        // target, which the name extraction below cannot read. Left to it, every
        // proof mentioning one reported UNDISCHARGED — an error that fails the
        // build — where ADR-0028 asks for a refusal on the ones Z3 cannot model
        // and a discharge on the ones it can.
        if (call.Target is MemberAccessExpr memberTarget)
            return EncodeMemberIntrinsic(memberTarget, call.Arguments, env);

        var name = call.Target switch
        {
            IdentifierExpr i => i.Name,
            QualifiedIdentifierExpr q => q.Parts[^1],
            _ => throw new EncoderUnknownException("call target is not a name"),
        };

        if (!_functionsByName.TryGetValue(name, out var callee))
        {
            throw new EncoderUnknownException($"call to `{name}` is not in-module");
        }

        if (callee.Params.Count != call.Arguments.Count)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` has {call.Arguments.Count} arg(s); expected {callee.Params.Count}");
        }

        // Lexical scoping: the callee body sees ONLY its own parameters,
        // not the caller's locals or proof-level forall bindings. Arguments
        // are still encoded in the caller's `env` (that's where they're
        // bound), but the callee frame starts fresh.
        var callEnv = new Environment();
        for (int i = 0; i < callee.Params.Count; i++)
        {
            var argSlot = _analysis.ResolveBaseTypeName(callee.Params[i].Type.Name);
            var argExpr = Encode(call.Arguments[i], env, argSlot);
            RefuseSlotMismatch(argExpr, callee.Params[i], $"argument {i + 1} to `{callee.Name}`");
            // The callee body computes with its parameter as the DECLARED type;
            // seed that width so inlined arithmetic is checked at the callee's
            // width, not the caller argument's (ADR-0009).
            BindIntoSlot(argExpr, callee.Params[i].Type, callee.Params[i].Name);
            callEnv.Bind(callee.Params[i].Name, argExpr);
        }

        // #499 — the callee only returns for arguments satisfying its own
        // `check` preconditions, so any use of its inlined value carries those
        // as facts. Assume them (bound to the argument expressions via callEnv)
        // when the call is reached unconditionally.
        if (_assumeCalleeChecks)
        {
            AssumeChecks(callee.Checks, callEnv, _calleeCheckAssumptions, _calleeCheckFloors);
        }
        else if (callee.Checks.Count > 0)
        {
            _droppedCalleeChecks++;
        }

        // #836 — the RETURN is a slot, and it was the one slot never guarded.
        // Every argument and every row input is checked against its declared
        // type; the caller then received the body's term carrying the BODY's
        // tag, and `callee.ReturnType` was never consulted, so a callee that
        // widens kept the narrower name across the call boundary.
        //
        // `SmtEncoder.BuildComparison` already answers this question one level
        // up — the row's left side is the function RESULT, so its DECLARED type
        // is the right source and a term tag is not. A call asks the same
        // question one level down.
        //
        // Refusing, not re-seeding: `SeedBaseType` keys on the hash-consed
        // `Expr.Id`, so re-tagging here would retype the term everywhere else it
        // appears, exactly as the caution on `RefuseSlotMismatch` says.
        var returned = EncodeFunctionBody(callee, callEnv);
        RefuseSlotMismatch(
            returned, callee.ReturnType, $"the return of `{callee.Name}`",
            $"the value `{callee.Name}` returns");
        return returned;
    }

    // A function whose inlining closure contains no branch node (`if`, `match`,
    // decision table) reaches every call unconditionally, so a callee's
    // precondition holds wherever its value is used. Any branch makes a nested
    // call potentially path-gated, so callee-check assumptions are dropped
    // rather than risk masking a counter-example in a sibling branch (#499).
    // `IsStraightLineRow` and `IsStraightLineClaim` ask the same question of the
    // expressions a claim writes (#979).
    private bool IsStraightLineClosure(FunctionDecl fn, HashSet<string> visiting)
    {
        if (fn.Body is null) return true;
        // Recursion is banned (#278); the guard is defence against malformed
        // source, and treating a re-entry as straight-line is safe here.
        if (!visiting.Add(fn.Name)) return true;
        try { return NoBranch(fn.Body, visiting); }
        finally { visiting.Remove(fn.Name); }
    }

    private bool NoBranch(AstNode? node, HashSet<string> visiting)
    {
        switch (node)
        {
            case null:
                return true;
            // Branch nodes: a call beneath any of these is only conditionally
            // reached.
            case IfStatement:
            case IfExpr:
            case MatchExpr:
            case TableExpr:
                return false;
            case Block b:
                foreach (var s in b.Statements)
                    if (!NoBranch(s, visiting)) return false;
                return NoBranch(b.TrailingExpr, visiting);
            case LetStatement l:
                return NoBranch(l.Value, visiting);
            case ReturnStatement r:
                return NoBranch(r.Value, visiting);
            case ExprStatement e:
                return NoBranch(e.Expression, visiting);
            case EmitStatement em:
                return NoBranch(em.Event, visiting);
            case RejectStatement rj:
                return NoBranch(rj.Error, visiting);
            case BinaryExpr bin:
                // `&&` and `||` short-circuit, so the RIGHT operand is evaluated
                // only when the left lets it through. A call there is reached on
                // one side of a decision, exactly as a call under an `if` is
                // (#979). A right operand that calls nothing decides nothing, so
                // the common `a > 0 && b < 10` keeps its assumption.
                if (ShortCircuits(bin.Operator) && ContainsCall(bin.Right)) return false;
                return NoBranch(bin.Left, visiting) && NoBranch(bin.Right, visiting);
            case UnaryExpr u:
                return NoBranch(u.Operand, visiting);
            case MemberAccessExpr m:
                return NoBranch(m.Object, visiting);
            case SomeExpr s:
                return NoBranch(s.Value, visiting);
            case ListExpr le:
                return le.Elements.All(x => NoBranch(x, visiting));
            case IndexExpr ix:
                return NoBranch(ix.Collection, visiting) && NoBranch(ix.Index, visiting);
            case RoundedDivisionExpr rd:
                return NoBranch(rd.Left, visiting) && NoBranch(rd.Right, visiting);
            case WithExpr w:
                if (!NoBranch(w.Base, visiting)) return false;
                return w.Assignments.All(a => NoBranch(a, visiting));
            case FieldAssignment fa:
                return NoBranch(fa.Value, visiting);
            case ConstructExpr c:
                return c.Assignments.All(a => NoBranch(a, visiting));
            case LambdaExpr la:
                return NoBranch(la.Body, visiting);
            case CallExpr call:
                foreach (var arg in call.Arguments)
                    if (!NoBranch(arg, visiting)) return false;
                var name = call.Target switch
                {
                    IdentifierExpr i => i.Name,
                    QualifiedIdentifierExpr q => q.Parts[^1],
                    _ => null,
                };
                if (name is not null && _functionsByName.TryGetValue(name, out var callee))
                    return IsStraightLineClosure(callee, visiting);
                return true;
            case IdentifierExpr:
            case QualifiedIdentifierExpr:
            case LiteralExpr:
            case NoneExpr:
                return true;
            // An unrecognised node might hide a branch; be conservative so a
            // callee precondition is never assumed on an unverified path.
            default:
                return false;
        }
    }

    private static bool ShortCircuits(string op) =>
        op is "&&" or "and" or "||" or "or";

    private static bool ContainsCall(AstNode? node)
    {
        if (node is null) return false;
        if (node is CallExpr) return true;
        foreach (var child in AstWalk.EvaluatedChildren(node))
        {
            if (ContainsCall(child)) return true;
        }
        return false;
    }

    // The PARAMETER owns the type, and a written binding type never overrides
    // it. `EncodeAssertionRow` binds this constant into the enclosing function's
    // parameter slot, so the parameter's declared type is the one the runtime
    // computes with. Reading the binding's spelling instead retyped the input
    // for the whole proof, and both directions were unsound. `forall (n:
    // Instant)` over an `Integer` parameter assumed the `Instant` host range on
    // a value that has none, so a false claim Verified. `forall (at: Integer)`
    // over an `Instant` parameter widened the obligation back to `Int64`, so an
    // unbounded shift Verified — the same defect this tier refuses when the
    // binding is written without a type.
    //
    // A binding that names no parameter keeps its written type. That is the
    // only case where the binding is the sole source.
    private TypeRef? ResolveBindingType(ForallBinding binding)
    {
        var match = _function.Params.FirstOrDefault(p => p.Name == binding.Name);
        if (match is not null) return match.Type;
        return binding.Type;
    }

    private Sort SortForType(TypeRef typeRef)
    {
        // Resolve the type through the alias chain across every module in scope
        // before mapping to a Z3 sort. A binding / parameter whose type is a
        // constrained alias (`type Foo: Decimal check ...`), a multi-hop alias,
        // or an alias imported from a sibling module must collapse to its
        // primitive base sort — otherwise it becomes an uninterpreted sort named
        // after the alias and any arithmetic on it refuses ("expected arithmetic
        // operand, got Foo").
        var baseName = _analysis.ResolveBaseTypeName(typeRef.Name);
        return SmtTypeMapping.SortFor(_ctx, baseName);
    }

    /// <summary>
    /// The one seam where a term enters a declared slot (#838): refuse when the
    /// term cannot carry the slot's obligations, then seed the slot's runtime
    /// width so the arithmetic reading it is checked at that width (ADR-0009).
    /// The width resolves through the alias chain, so <c>type Count: Int32</c>
    /// carries the 32-bit bound. Returns it for the callers that also bound the
    /// slot's own runtime range. The rule is about this encoder's reading
    /// ability, not about what the language permits — the analyzer owns
    /// legality.
    /// <para>
    /// Every binding site routes through here, and
    /// <c>SlotObligationTests.EveryBindingSite_ReachesTheSeam_AndOnlyTheSeamSeeds</c>
    /// holds that in both directions.
    /// </para>
    /// </summary>
    private SmtExprEncoder.IntWidth BindIntoSlot(Expr written, TypeRef slotType, string slotName)
    {
        var baseName = _analysis.ResolveBaseTypeName(slotType.Name);
        if (!SlotObligation.CanCarry(written, baseName))
        {
            // States what the encoder knows — that it cannot record the
            // obligation — never a claim about the value, which it cannot type.
            // `rounded ... to 0` is not offered: ProofRefusalPredicate refuses
            // every rounded division before this encoder runs.
            throw new SlotObligationRefusalException(
                "defect-freedom could not be established — no whole-number width obligation can be " +
                $"recorded for the value written into the `{baseName}` slot `{slotName}`, so every " +
                "`+`/`-`/`*` reading that slot goes unchecked; write the input at the slot's declared " +
                "type, or state the claim as a `conjecture` or as concrete `verify` rows (ADR-0009)");
        }
        var width = SmtExprEncoder.WidthForBaseType(baseName);
        _exprEncoder.SeedIntWidth(written, width);
        return width;
    }

    // Cap the rendered bindings so a wide counter-example doesn't flood the
    // diagnostic, but make the truncation visible: a silently-dropped binding
    // can be exactly the witness the author needs to reproduce the failure
    // (#424), so the omitted count is appended rather than vanishing.
    private const int MaxModelBindings = 8;

    // Pull the model's witnesses into an ordered (name, value) list, cleaned of
    // Z3-render noise. Sorted by name (Ordinal) so the counter-example renders
    // identically across runs and processes — the same determinism contract
    // WitnessPrettyPrinter holds for the structured witness.
    private static List<(string Name, string Value)> ExtractBindings(Model model)
    {
        var bindings = new List<(string Name, string Value)>();
        // Zero-arity decls are plain constants (the forall-bound witnesses).
        foreach (var c in model.ConstDecls)
        {
            var name = c.Name.ToString();
            if (IsEncoderInternal(name)) continue;
            bindings.Add((name, CleanValue(model.ConstInterp(c))));
        }
        // Member projections are encoded as uninterpreted functions; their
        // model is a FunctionInterpretation, so calling ConstInterp on them
        // throws ("Non-zero arity functions have FunctionInterpretations").
        // Render the interpretation instead — that's where a witness value
        // like `Field_Rate(o) = 1/2` actually lives. Z3 can return a null
        // interpretation for a decl that carries none; guard so a counter-example
        // degrades to a placeholder rather than throwing on a failed proof.
        foreach (var f in model.FuncDecls)
        {
            var name = f.Name.ToString();
            if (IsEncoderInternal(name)) continue;
            var interp = model.FuncInterp(f);
            bindings.Add((name, interp is null ? "<unknown>" : CleanFuncInterp(interp)));
        }
        bindings.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return bindings;
    }

    // A symbol the encoder minted for its own bookkeeping. It is a model
    // constant like any witness, so nothing but the name separates the two, and
    // left in, it spends the MaxModelBindings cap ahead of every input that
    // Ordinal order sorts after it. A `Failed` verdict promises the input that
    // breaks the rule, and only the inputs can keep that promise. The claim is
    // EncoderTypeContextTests.ACounterExampleOverManyLiterals_NamesEveryInputAndNothingElse.
    private static bool IsEncoderInternal(string name) =>
        name.StartsWith(SmtExprEncoder.TimeLiteralPrefix, StringComparison.Ordinal);

    private static string CleanValue(Expr? value) => value?.ToString() ?? "?";

    private static string CleanFuncInterp(FuncInterp interp)
    {
        // A projection over a single witness collapses to the `else` value;
        // render it bare (dropping the `else` keyword that made the raw output
        // read as Z3 syntax) since there is nothing to disambiguate it from.
        if (interp.Entries.Length == 0)
            return interp.Else?.ToString() ?? "?";
        // Rare: explicit point entries. Render them, then the fallback value.
        var parts = interp.Entries
            .Select(e => $"({string.Join(", ", e.Args.Select(a => a.ToString()))}) -> {e.Value}")
            .ToList();
        parts.Add($"else {interp.Else}");
        return string.Join(" ", parts);
    }

    // Structured counter-example: a Shape whose fields are the (capped) named
    // witnesses, so WitnessPrettyPrinter (the #276 / #204 failure renderer) can
    // present it on the LSP diff surface and `trulic why` instead of the raw
    // model string. Bounded to the same MaxModelBindings slice as the detail
    // string; an omitted-binding count is surfaced as a marker field so the
    // truncation is visible rather than a silently narrower witness (#424).
    private static WitnessModel? BuildWitness(List<(string Name, string Value)> shown, int omitted)
    {
        if (shown.Count == 0) return null;
        var fields = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        foreach (var (name, value) in shown)
            fields[name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: value);
        if (omitted > 0)
        {
            // A marker key Z3 can't produce (const / func names are
            // identifiers), so it never collides with a real binding; it sorts
            // last under Ordinal, reading as a trailing "N more" note.
            fields["…"] = new WitnessModel(
                WitnessKind.Primitive,
                PrimitiveValue: $"{omitted} more binding{(omitted == 1 ? "" : "s")} omitted");
        }
        return new WitnessModel(WitnessKind.Shape, Fields: fields);
    }

    public void Dispose() => _ctx.Dispose();

    /// <summary>Per-frame symbol → Z3 expression table; supports nested let-scopes.</summary>
    private sealed class Environment
    {
        private readonly Dictionary<string, Expr> _table;

        public Environment() => _table = new Dictionary<string, Expr>(StringComparer.Ordinal);
        private Environment(Dictionary<string, Expr> seed) => _table = seed;

        /// <summary>
        /// Wrap an existing table back into an Environment. Used by the
        /// fallback hook to recover the typed env when control flows back
        /// from <see cref="SmtExprEncoder"/>. Always copies — the new
        /// environment is mutable (callees Bind into it for their
        /// parameters), so sharing the caller's dictionary directly would
        /// leak callee bindings back into the caller frame.
        /// </summary>
        public static Environment Wrap(IReadOnlyDictionary<string, Expr> table)
        {
            var copy = new Dictionary<string, Expr>(StringComparer.Ordinal);
            foreach (var kv in table) copy[kv.Key] = kv.Value;
            return new Environment(copy);
        }

        /// <summary>Read-only view of the symbol table, for passing to <see cref="SmtExprEncoder"/>.</summary>
        public IReadOnlyDictionary<string, Expr> Table => _table;

        public void Bind(string name, Expr value) => _table[name] = value;

        public bool Has(string name) => _table.ContainsKey(name);

        public bool TryGet(string name, out Expr value) => _table.TryGetValue(name, out value!);

        public Environment Fork() => new(new Dictionary<string, Expr>(_table, StringComparer.Ordinal));
    }
}

internal class EncoderUnknownException : Exception
{
    public EncoderUnknownException(string message) : base(message) { }
}

/// <summary>
/// A construct the encoder <em>deliberately declines</em> rather than one it
/// merely does not translate: the encoding that would close the obligation
/// would not mean what the language says (#367 — an opaque sort's <c>=</c> is
/// not any composite's declared equality). Derives from
/// <see cref="EncoderUnknownException"/> so the module-VC generators, which
/// already map an untranslatable construct to <c>Refused</c>, need no change;
/// the proof path catches it explicitly to report <c>Refused</c> with
/// <c>EqualityInexpressible</c> instead of an encoder error.
/// </summary>
internal class EncoderRefusalException : EncoderUnknownException
{
    public EncoderRefusalException(string message) : base(message) { }
}

/// <summary>
/// An ORDERING this tier cannot state (#908). Separate from its base so the
/// refusal carries <c>RefusedOperator</c> — a widenable can't-yet — rather than
/// <c>EqualityInexpressible</c>, which
/// <c>docs/spec/verification-result.CHANGELOG.md</c> writes for an equality
/// position. Discriminating by exception TYPE leaves every sibling refusal on
/// the reason it already had: <c>DateTime</c> arithmetic, and every OPERAND the
/// encoder cannot state, which refuses before any operator is read.
/// </summary>
internal sealed class EncoderOrderingRefusalException : EncoderRefusalException
{
    public EncoderOrderingRefusalException(string message) : base(message) { }
}

/// <summary>
/// A slot bind the encoder declines because the written term cannot carry the
/// slot's ADR-0009 runtime-width obligation (#838). Separate from
/// <see cref="EncoderRefusalException"/> so the discharge reports
/// <c>DefectFreedomUnproven</c> rather than an equality the encoder cannot
/// express.
/// </summary>
internal sealed class SlotObligationRefusalException : EncoderUnknownException
{
    public SlotObligationRefusalException(string message) : base(message) { }
}
