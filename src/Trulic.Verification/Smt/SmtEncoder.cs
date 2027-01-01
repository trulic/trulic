using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using DischargeStatus = Trulic.Verification.ProofPolicy.Discharge;

namespace Trulic.Verification.Smt;

internal sealed partial class SmtEncoder : IDisposable
{
    private readonly Context _ctx;

    private readonly BoundFunctionDecl? _function;

    private readonly bool _ownsContext;

    private readonly HashSet<string> _inlining = new(StringComparer.Ordinal);

    private readonly Dictionary<string, BoundFunctionDecl> _functionsByName;
    private readonly Dictionary<string, BoundFunctionDecl> _extraFunctions = new(StringComparer.Ordinal);
    private readonly ModuleAnalysis _analysis;
    private readonly BoundModule _hir;

    private List<(BoolExpr When, string? Kind)>? _rejectionArms;

    /// <summary>One way a compared body rejects: its path, and the kind and the payload values it leaves with. Without
    /// a kind the tier cannot compare it.</summary>
    private sealed record BodyRejection(
        BoolExpr When, RejectionKind? Kind, IReadOnlyList<BoundExpr> Payload, Environment Frame);

    // The rejections of the body that a comparison of two calls encodes, in the order they run; null otherwise.
    private List<BodyRejection>? _bodyRejections;
    // Each payload part the tier could not read: where an input reaches it, why, and whether that place is outside
    // the rows' assumptions, as the rejection of a failed check is.
    private readonly List<(BoolExpr Reached, string Reason, bool OutsideRows)> _unreadPayloads = [];

    // The checks of the function that a row has passed so far, while its checks and body encode; null otherwise.
    private List<BoolExpr>? _rowPassedChecks;

    private bool _inRowPattern;
    private bool _claimingRejection;

    private List<(string? Callee, int Line)>? _rejectionArmLines;

    private readonly List<string> _inlinedCallees = new();

    private readonly List<(ChannelSet Channels, RejectionScope Scope)> _channelFrames = new();

    // The rejection scope of each function's declaring module.
    private readonly Dictionary<BoundFunctionDecl, RejectionScope> _scopes = new(SameSyntax.Instance);

    private readonly HashSet<object> _modelledLandings = new(ReferenceEqualityComparer.Instance);
    private readonly SmtExprEncoder _exprEncoder;

    private readonly List<BoolExpr> _calleeCheckAssumptions = new();
    private readonly List<UnsatCoreAssumption> _calleeCheckEvidence = new();

    private readonly List<int> _calleeCheckFloors = new();

    private readonly List<(BoundCheck Clause, Environment Frame)> _calleeCheckSources = new();

    private readonly List<string> _calleeCheckOwners = new();

    private readonly List<BoolExpr> _inputWidthBounds = new();

    private readonly List<BoolExpr> _representableInputBounds = new();

    private int _bodyDepth;

    internal bool ResolveRecordWitnesses { get; init; }

    internal bool CompareCalleeRejections { get; init; }

    internal Action<IReadOnlyList<BoolExpr>>? AntecedentSink { get; init; }

    internal SmtEncoder(BoundFunctionDecl function, BoundModule hir, IReadOnlyList<BoundFunctionDecl>? extraFunctions = null)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(hir);

        _function = function;
        _ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        _ownsContext = true;
        var analysis = hir.Analysis;
        _functionsByName = FunctionsByName(hir);
        if (extraFunctions is not null)
            foreach (var extra in extraFunctions)
                _extraFunctions[extra.Name] = extra;
        _analysis = analysis;
        _hir = hir;

        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            (owner, member) => hir.Checks(analysis.MemberAliasChecks(owner, member)), new MatchVariantModel(hir))
        {
            MemberReadRefusal = analysis.MemberReadRefusal,
            MemberRecordOf = analysis.MemberRecordOf,
            Hir = hir,
        };
        _exprEncoder.Encoded = RecordLandingRejections;
        _exprEncoder.StatementArm = (arm, env) => EncodeBlock(arm, Environment.Wrap(env));
    }

    private static Dictionary<string, BoundFunctionDecl> FunctionsByName(BoundModule hir)
    {
        var byName = new Dictionary<string, BoundFunctionDecl>(StringComparer.Ordinal);
        foreach (var fn in hir.DeclarationsOf<BoundFunctionDecl>())
            byName.TryAdd(fn.Name, fn);
        return byName;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "A module-VC encoder borrows the caller's context and creates none, so "
            + "its Dispose closes nothing. It is kept alive by the fallback delegate the returned "
            + "expression encoder holds, and it dies with it.")]
    internal static SmtExprEncoder ForModuleVc(
        Context ctx,
        BoundModule hir,
        Func<string, string, string?>? memberType = null,
        Func<string, string, IReadOnlyList<BoundCheck>>? memberChecks = null,
        bool withMemberChecks = true)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(hir);
        return new SmtEncoder(
            ctx,
            hir,
            memberType ?? hir.Analysis.MemberBaseTypeName,
            withMemberChecks
                ? memberChecks ?? ((owner, member) => hir.Checks(hir.Analysis.MemberAliasChecks(owner, member)))
                : null)._exprEncoder;
    }

    private SmtEncoder(
        Context ctx,
        BoundModule hir,
        Func<string, string, string?> memberType,
        Func<string, string, IReadOnlyList<BoundCheck>>? memberChecks)
    {
        _function = null;
        _ctx = ctx;
        _ownsContext = false;
        var analysis = hir.Analysis;
        _functionsByName = FunctionsByName(hir);
        _analysis = analysis;
        _hir = hir;
        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, memberType, new DeclaredEqualityModel(analysis),
            memberChecks, new MatchVariantModel(hir))
        {
            MemberReadRefusal = analysis.MemberReadRefusal,
            MemberRecordOf = analysis.MemberRecordOf,
            Hir = hir,
        };
        _exprEncoder.Encoded = RecordLandingRejections;
        _exprEncoder.StatementArm = (arm, env) => EncodeBlock(arm, Environment.Wrap(env));
    }

    /// <summary>The built-in base type of the value the typed IR types <paramref name="node"/> with.</summary>
    private string? BuiltInBaseOf(BoundExpr node) =>
        _hir.TypeAt(node) is { } type
        && _analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;

    private BoundFunctionDecl Function => _function
        ?? throw new InvalidOperationException(
            "this encoder was built for the module-VC tier, which discharges no proof row "
            + "and has no enclosing function.");

    public Context Context => _ctx;

    public readonly record struct DischargeResult(
        DischargeStatus Status,
        string? Detail,
        VerificationFailureReason? Reason = null,
        WitnessModel? Witness = null,
        ProofEvidenceReport? ProofEvidence = null,
        DefectCounterexample? Defect = null,
        bool ConcreteDomain = false,
        string? UnreadCheck = null);

    public readonly record struct DefectCounterexample(DefectKind Kind, string Detail, WitnessModel? Witness);

    internal DischargeResult Discharge(
        BoundForall proof,
        bool collectProofEvidence = false,
        Action<PrimaryProofQuery>? captureVerifiedQuery = null)
    {
        ArgumentNullException.ThrowIfNull(proof);

        try
        {
            _exprEncoder.UnreadCheck = null;
            var discharge = DischargeInternal(proof, collectProofEvidence, captureVerifiedQuery);
            return discharge.Status == DischargeStatus.Failed && _exprEncoder.OpenComparison is { } open
                ? new DischargeResult(DischargeStatus.Refused, open, VerificationFailureReason.EqualityInexpressible)
                : discharge with { UnreadCheck = _exprEncoder.UnreadCheck };
        }
        catch (SlotObligationRefusalException ex)
        {
            return new DischargeResult(DischargeStatus.Refused, ex.Message,
                VerificationFailureReason.DefectFreedomUnproven);
        }
        catch (EncoderRefusalException ex)
        {
            if (ex.Reason == VerificationFailureReason.OperationalResourceFailure)
                return new DischargeResult(DischargeStatus.Unverified, ex.Message, ex.Reason);
            return new DischargeResult(DischargeStatus.Refused, ex.Message, ex.Reason);
        }
        catch (EncoderUnknownException ex) when (ex is not EncoderResourceException)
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

    internal DischargeResult FindDomainInput(BoundForall proof)
    {
        _findDomainInput = true;
        try { return Discharge(proof); }
        finally { _findDomainInput = false; }
    }

    private bool _findDomainInput;

    private DischargeResult DomainInput(
        IReadOnlyList<BoolExpr> assumptions, IReadOnlyList<RowEncoding> rows, IReadOnlyList<BoolExpr> goals,
        Expr[] evaluations, BoundForall proof, IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields,
        IReadOnlyList<UnionInput> unionInputs, IReadOnlyList<RecordInput> recordInputs)
    {
        using var solver = SolverBounds.NewSolver(_ctx, 0);
        foreach (var assumption in assumptions) solver.Assert(assumption);
        foreach (var axiom in _exprEncoder.DomainAxioms) solver.Assert(axiom);
        foreach (var bound in _inputWidthBounds) solver.Assert(bound);
        var row = RowDomain(rows.Single());
        solver.Assert(row);
        var answer = solver.Check(evaluations);
        return answer switch
        {
            Status.SATISFIABLE => BuildFailure(
                solver.Model, goals, proof, recordFields, unionInputs, recordInputs, _exprEncoder.IsMintedSymbol)
                with { ConcreteDomain = ConcreteDomain(proof, assumptions, row) },
            Status.UNSATISFIABLE => new DischargeResult(DischargeStatus.Verified, null),
            _ => new DischargeResult(
                DischargeStatus.Unverified,
                $"solver returned unknown{SolverUnknown.Describe(solver.ReasonUnknown)}",
                SolverUnknown.Classify(solver.ReasonUnknown)),
        };
    }

    // A bounded integer or Boolean model needs no conversion. An abstract projection or a
    // real-valued constraint needs a concrete run before the input can witness reachability.
    private bool ConcreteDomain(BoundForall proof, IReadOnlyList<BoolExpr> assumptions, BoolExpr row)
    {
        const TermFeatures abstractTerms = TermFeatures.HasReal | TermFeatures.HasUninterpApp
            | TermFeatures.HasUninterpEq | TermFeatures.HasSeq | TermFeatures.HasDistinct;
        return proof.Bindings.All(binding => _hir.RangeOf(binding) is { } type
                && _analysis.BaseTypeName(type) is "Integer" or "Boolean")
            && (row.Features & abstractTerms) == 0
            && assumptions.All(fact => (fact.Features & abstractTerms) == 0);
    }

    private BoolExpr RowDomain(RowEncoding row)
    {
        var parts = row.Assumptions.ToList();
        if (row.BodyRejects is { } rejects) parts.Add(_ctx.MkNot(rejects));
        return parts.Count switch
        {
            0 => _ctx.MkTrue(),
            1 => parts[0],
            _ => _ctx.MkAnd(parts.ToArray()),
        };
    }

    private DischargeResult DischargeInternal(
        BoundForall proof,
        bool collectProofEvidence,
        Action<PrimaryProofQuery>? captureVerifiedQuery)
    {
        _calleeCheckAssumptions.Clear();
        _calleeCheckEvidence.Clear();
        _calleeCheckFloors.Clear();
        _calleeCheckSources.Clear();
        _calleeCheckOwners.Clear();
        _inputWidthBounds.Clear();
        _representableInputBounds.Clear();
        _unreadPayloads.Clear();
        _exprEncoder.DropObligationsSince(0);
        _fieldReadMark = _exprEncoder.InputFieldReadCount;

        var env = new Environment();

        foreach (var binding in proof.Bindings)
        {
            var resolvedType = _hir.RangeOf(binding);
            if (resolvedType is null)
            {
                throw new EncoderUnknownException(
                    $"binding `{binding.Name}` has no resolvable type");
            }
            var sort = SortForType(resolvedType);
            var z3Const = _ctx.MkConst(_ctx.MkSymbol(binding.Name), sort);
            var bindWidth = BindIntoSlot(z3Const, resolvedType, binding.Name);
            SeedInputBaseType(z3Const, resolvedType);
            AddInputWidthBound(z3Const, bindWidth);
            AddRepresentableInputBound(z3Const, resolvedType);
            env.Bind(binding.Name, z3Const);
        }

        var unionInputs = UnionInputs(proof, env);

        var assumptions = new List<BoolExpr>();
        var trackedAssumptions = new List<UnsatCoreAssumption>();
        assumptions.AddRange(_representableInputBounds);

        AssumeBindingAliasChecks(proof, env, assumptions, trackedAssumptions);
        AssumeAntecedentObligations(0, assumptions);
        var filterChecks = _calleeCheckAssumptions.Count;
        var filterFacts = assumptions.Count;
        var filterObligations = 0;
        List<(BoolExpr When, string? Kind)>? rejections = null;
        if (proof.Where is { } where)
        {
            _rejectionArms = [];
            BoolExpr condition;
            try
            {
                condition = Encode(where, env) as BoolExpr
                    ?? throw new EncoderUnknownException("`where` clause did not encode as Boolean");
                rejections = _rejectionArms;
            }
            finally { _rejectionArms = null; }

            if (CompareCalleeRejections)
                AssumeAntecedentObligations(0, assumptions);
            filterObligations = _exprEncoder.OverflowObligations.Count;
            assumptions.Add(condition);
            if (!CompareCalleeRejections && rejections is { Count: > 0 })
                assumptions.Add(_ctx.MkNot(Disjoin(rejections.Select(r => r.When))));
            trackedAssumptions.Add(new UnsatCoreAssumption(
                condition, new ProofAssumption("where clause", where.Location.Line, where.Location.Column)));
        }

        var filterAxioms = _exprEncoder.DomainAxioms.Count;
        var rows = new List<RowEncoding>(proof.Rows.Length);
        foreach (var assertion in proof.Rows)
        {
            rows.Add(EncodeAssertion(assertion, env));
        }
        var goals = rows.Select(r => r.Goal).ToList();
        var recordFields = EncodeRecordFields(proof, env);
        var recordInputs = RecordInputs(proof, env, unionInputs);

        BoolExpr conjunction = goals.Count switch
        {
            0 => _ctx.MkTrue(),
            1 => goals[0],
            _ => _ctx.MkAnd(goals.ToArray()),
        };

        assumptions.AddRange(_calleeCheckAssumptions);
        trackedAssumptions.AddRange(_calleeCheckEvidence);

        var evaluations = goals.Cast<Expr>()
            .Concat(recordFields.SelectMany(f => WithReads(f.Value)))
            .Concat(unionInputs.SelectMany(u => u.Recognisers.Select(r => r.Test)))
            .Concat(unionInputs.SelectMany(u => u.Recognisers.SelectMany(r => r.Readings.SelectMany(reading => WithReads(reading.Value)))))
            .Concat(recordInputs.SelectMany(r => Leaves(r.Fields)))
            .ToArray();
        if (_findDomainInput)
            return DomainInput(assumptions, rows, goals, evaluations, proof, recordFields, unionInputs, recordInputs);

        assumptions.AddRange(_exprEncoder.DomainAxioms);
        if (CompareCalleeRejections)
            assumptions.AddRange(_inputWidthBounds);
        AntecedentSink?.Invoke(assumptions);
        BoolExpr fullGoal = assumptions.Count switch
        {
            0 => conjunction,
            1 => _ctx.MkImplies(assumptions[0], conjunction),
            _ => _ctx.MkImplies(_ctx.MkAnd(assumptions.ToArray()), conjunction),
        };

        DischargeResult Counterexample(RemoteModel model, string? lead) =>
            BuildFailure(model, goals, proof, recordFields, unionInputs, recordInputs, _exprEncoder.IsMintedSymbol, lead);

        BoolExpr? filterRejection = null;
        // The filter runs before its truth or any successful call in a row can be assumed.
        if (!CompareCalleeRejections && rejections is not null
            && (filterObligations > 0 || filterChecks < _calleeCheckAssumptions.Count || rejections.Count > 0))
        {
            List<BoolExpr> inputs = [.. assumptions.Take(filterFacts), .. _inputWidthBounds,
                .. _exprEncoder.DomainAxioms.Take(filterAxioms), .. _calleeCheckAssumptions.Take(filterChecks)];
            var checks = CalleeChecksSince(filterChecks);
            var defect = CheckOverflowSlice(0, filterObligations, inputs, checks, evaluations,
                (model, lead) => Counterexample(model, $"{lead} in the `where` clause"));
            if (defect is not null) return defect.Value;

            if (checks.Count > 0 || rejections.Count > 0)
            {
                var rejected = _ctx.MkOr([.. checks.Select(c => _ctx.MkNot(c.Condition)), .. rejections.Select(r => r.When)]);
                filterRejection = _ctx.MkAnd([.. inputs, rejected]);
            }
        }

        var inWidth = _ctx.MkAnd([.. _inputWidthBounds]);
        using var solver = SolverBounds.NewSolver(_ctx, coreFallback: CompareCalleeRejections);
        solver.Assert(_ctx.MkNot(fullGoal));
        var status = solver.Check([.. evaluations, inWidth]);
        // Most claims hold for every mathematical integer, and the bounds make a query harder. A claim that fails only
        // for a number that no `Integer` holds needs them.
        if (status == Status.SATISFIABLE && solver.Model.Eval(inWidth) == "false")
        {
            assumptions.AddRange(_inputWidthBounds);
            solver.Assert(inWidth);
            status = solver.Check(evaluations);
        }
        var primaryQuery = status == Status.UNSATISFIABLE && captureVerifiedQuery is not null
            ? solver.ToString()
            : null;

        return status switch
        {
            Status.UNSATISFIABLE => BuildVerifiedResult(
                assumptions, trackedAssumptions, rows, collectProofEvidence,
                primaryQuery, captureVerifiedQuery, evaluations, Counterexample, filterRejection),
            Status.SATISFIABLE => Counterexample(solver.Model, null),
            _ => new DischargeResult(
                DischargeStatus.Unverified,
                $"solver returned unknown{SolverUnknown.Describe(solver.ReasonUnknown)}",
                SolverUnknown.Classify(solver.ReasonUnknown)),
        };
    }

    private DischargeResult BuildVerifiedResult(
        IReadOnlyList<BoolExpr> assumptions,
        IReadOnlyList<UnsatCoreAssumption> trackedAssumptions,
        IReadOnlyList<RowEncoding> rows,
        bool collectProofEvidence,
        string? primaryQuery,
        Action<PrimaryProofQuery>? captureVerifiedQuery,
        Expr[] evaluations,
        Func<RemoteModel, string?, DischargeResult> counterexample,
        BoolExpr? filterRejection)
    {
        var defect = DischargeDefectFreedom(assumptions, rows, evaluations, counterexample);
        if (defect is not null) return defect.Value;
        // A rejection on one input cannot hide a counterexample or a defect on another.
        if (filterRejection is not null)
        {
            using var rejection = SolverBounds.NewSolver(_ctx);
            rejection.Assert(filterRejection);
            var status = rejection.Check(evaluations);
            if (status == Status.UNKNOWN)
                return new(DischargeStatus.Unverified,
                    $"solver returned unknown for a call in the `where` clause{SolverUnknown.Describe(rejection.ReasonUnknown)}",
                    SolverUnknown.Classify(rejection.ReasonUnknown));
            if (status == Status.SATISFIABLE)
                return new(DischargeStatus.Unverified,
                    "a call in the `where` clause may reject before the filter returns a Boolean",
                    VerificationFailureReason.SolverIncomplete);
        }
        if (ReachedUnreadPayload(assumptions, rows, evaluations) is { } unread) return unread;

        var result = new DischargeResult(
            DischargeStatus.Verified,
            null,
            ProofEvidence: collectProofEvidence
                ? ToEvidenceReport(UnsatCoreAnalyzer.Analyze(
                    _ctx,
                    assumptions,
                    trackedAssumptions,
                    rows.Select(r => new UnsatCoreObligation(
                        r.Comparison,
                        r.Assumptions,
                        r.TrackedAssumptions,
                        r.Line,
                        r.Column)).ToList()))
                : null);
        if (primaryQuery is not null)
        {
            static string Digest(BoolExpr expression) =>
                Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(SmtLib2Emitter.EmitExpr(expression))));

            captureVerifiedQuery!(new PrimaryProofQuery(primaryQuery, new QueryAssumptions(
                [.. assumptions.Select(Digest)],
                [.. rows.Select(row => new RowAssumptions(row.Line, row.Column, [.. row.Assumptions.Select(Digest)]))])));
        }
        return result;
    }

    private static ProofEvidenceReport ToEvidenceReport(
        IReadOnlyList<ProofObligationEvidence>? obligations) =>
        obligations is null
            ? new ProofEvidenceReport(ProofEvidenceAvailability.Unavailable, [])
            : new ProofEvidenceReport(ProofEvidenceAvailability.Available, obligations);

    private readonly record struct RowEncoding(
        BoolExpr Goal,
        BoolExpr Comparison,
        IReadOnlyList<BoolExpr> Assumptions,
        IReadOnlyList<UnsatCoreAssumption> TrackedAssumptions,
        int Line,
        int Column,
        IReadOnlyList<DefectRegion> Regions,
        BoolExpr? BodyRejects = null);

    private readonly record struct DefectRegion(
        int Start, int End, IReadOnlyList<BoolExpr> Extra, IReadOnlyList<GatedCheck> Gated);

    private readonly record struct GatedCheck(int Floor, BoolExpr Condition);

    private DischargeResult? DischargeDefectFreedom(
        IReadOnlyList<BoolExpr> globalAssumptions,
        IReadOnlyList<RowEncoding> rows,
        Expr[] evaluations,
        Func<RemoteModel, string?, DischargeResult> counterexample)
    {
        if (_exprEncoder.OverflowObligations.Count == 0) return null;

        var baseAssumptions = new List<BoolExpr>(globalAssumptions);
        baseAssumptions.AddRange(_inputWidthBounds);

        foreach (var row in rows)
        {
            foreach (var region in row.Regions)
            {
                var antecedent = new List<BoolExpr>(baseAssumptions);
                antecedent.AddRange(region.Extra);
                var rowScope = CheckOverflowSlice(region.Start, region.End, antecedent, region.Gated, evaluations, counterexample);
                if (rowScope is not null) return rowScope;
            }
        }
        return null;
    }

    private void AddInputWidthBound(Expr z3Const, SmtExprEncoder.IntWidth width)
    {
        if (z3Const is not IntExpr intConst) return;
        var (min, max, _) = BoundsFor(SmtExprEncoder.RangeFor(width), real: false);
        _inputWidthBounds.Add(_ctx.MkGe(intConst, min));
        _inputWidthBounds.Add(_ctx.MkLe(intConst, max));
    }

    private void AddRepresentableInputBound(Expr z3Const, ScopeType typeRef)
    {
        var baseName = _analysis.BaseTypeName(typeRef);
        if (z3Const is IntExpr intConst && SmtTypeMapping.TemporalDomain(baseName) is { } domain)
        {
            _representableInputBounds.Add(_ctx.MkGe(intConst, (IntExpr)_ctx.MkInt(domain.Min)));
            _representableInputBounds.Add(_ctx.MkLe(intConst, (IntExpr)_ctx.MkInt(domain.Max)));
            return;
        }
        if (z3Const is ArithExpr realConst && realConst.IsReal
            && SmtTypeMapping.DecimalDomain(baseName) is not null)
        {
            var (min, max, _) = BoundsFor(SmtExprEncoder.DecimalRange, real: true);
            _representableInputBounds.Add(_ctx.MkGe(realConst, min));
            _representableInputBounds.Add(_ctx.MkLe(realConst, max));
            _exprEncoder.NoteDecimalInput(realConst);
        }
    }

    internal IReadOnlyList<ArithExpr> DecimalInputs => _exprEncoder.DecimalInputs;

    private DischargeResult? CheckOverflowSlice(
        int start, int end, List<BoolExpr> antecedent, IReadOnlyList<GatedCheck> gated,
        Expr[] evaluations, Func<RemoteModel, string?, DischargeResult> counterexample)
    {
        if (start >= end) return null;
        var obligations = _exprEncoder.OverflowObligations;

        using var solver = SolverBounds.NewSolver(_ctx);
        if (antecedent.Count > 0) solver.Assert(_ctx.MkAnd(antecedent.ToArray()));

        var seen = new HashSet<(SmtExprEncoder.RuntimeRange Range, uint TermId, uint GuardId, uint Condition, DefectKind Kind, bool CheckRange)>();
        for (int i = start; i < end; i++)
        {
            var ob = obligations[i];
            var guardId = ob.PathGuard is null ? 0u : ob.PathGuard.Id;
            if (!seen.Add((ob.Range, ob.Term.Id, guardId, ob.Condition?.Id ?? 0, ob.Kind, ob.CheckRange))) continue;
            var (min, max, rangeName) = BoundsFor(ob.Range, ob.Term.IsReal);
            var violation = _ctx.MkNot(_exprEncoder.InRange(ob with { PathGuard = null }));

            solver.Push();
            foreach (var g in gated)
                if (i >= g.Floor) solver.Assert(g.Condition);
            if (ob.PathGuard is not null) solver.Assert(ob.PathGuard);
            solver.Assert(violation);
            var s = solver.Check(evaluations);
            solver.Pop();

            if (s == Status.SATISFIABLE)
            {
                var found = counterexample(solver.Model, $"{ob.Kind.Label()} is reachable");
                return DefectRefusal(
                    $"{ob.Kind.Label()} is reachable — the {rangeName} range obligation fails over the quantified domain")
                    with { Defect = new DefectCounterexample(ob.Kind, found.Detail!, found.Witness) };
            }
            if (s != Status.UNSATISFIABLE)
            {
                return DefectRefusal(
                    $"defect-freedom could not be established — the solver could not bound an intermediate to the {rangeName} range");
            }
        }
        return null;
    }

    private void AssumeAntecedentObligations(int mark, List<BoolExpr> assumptions)
    {
        var obligations = _exprEncoder.OverflowObligations;
        for (int i = mark; i < obligations.Count; i++)
        {
            assumptions.Add(_exprEncoder.InRange(obligations[i]));
        }
        _exprEncoder.DropObligationsSince(mark);
    }

    private (ArithExpr Min, ArithExpr Max, string Name) BoundsFor(
        SmtExprEncoder.RuntimeRange range, bool real)
    {
        var (min, max) = (SmtExprEncoder.Numeral(range.Min), SmtExprEncoder.Numeral(range.Max));
        return real
            ? ((ArithExpr)_ctx.MkReal(min), (ArithExpr)_ctx.MkReal(max), range.Name)
            : ((ArithExpr)_ctx.MkInt(min), (ArithExpr)_ctx.MkInt(max), range.Name);
    }

    private static DischargeResult DefectRefusal(string detail) =>
        new(DischargeStatus.Refused,
            detail + "; bound the input with a `where` clause on the claim or a `check` precondition so `Verified` can promise defect-freedom (ADR-0009)",
            VerificationFailureReason.DefectFreedomUnproven);

    private DischargeResult BuildFailure(
        RemoteModel model, IReadOnlyList<BoolExpr> goals, BoundForall proof,
        IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields,
        IReadOnlyList<UnionInput> unionInputs, IReadOnlyList<RecordInput> recordInputs, Func<string, bool> minted,
        string? lead = null)
    {
        var types = proof.Bindings.ToDictionary(binding => binding.Name,
            binding => _hir.RangeOf(binding) is { } type ? _hir.Analysis.BaseTypeName(type) : null, StringComparer.Ordinal);
        var bindings = ExtractBindings(model, minted)
            .ConvertAll(binding => (binding.Name, Value: SmtTimeLiteral.Show(types.GetValueOrDefault(binding.Name), binding.Value)));
        var cases = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        var symbols = bindings.ToDictionary(binding => binding.Name, binding => binding.Value, StringComparer.Ordinal);
        for (var i = 0; i < bindings.Count; i++)
        {
            var (name, value) = bindings[i];
            var symbol = ModelText.Of(value);
            bindings[i] = (name, symbol?.Shown ?? ModelText.Numbered(value));
            if (symbol is { Witness: var symbolWitness }) cases[name] = symbolWitness;
        }
        foreach (var input in unionInputs)
        {
            var index = bindings.FindIndex(b => string.Equals(b.Name, input.Name, StringComparison.Ordinal));
            var chosen = input.Recognisers.FirstOrDefault(option => option.HeldIn(model));
            if (index < 0 || chosen is null) continue;
            var (text, witness) = ShowCase(_exprEncoder, model, chosen.Variant, chosen.Readings, _fieldReadMark);
            bindings[index] = (input.Name, text);
            if (witness is not null) cases[input.Name] = witness;
        }
        foreach (var input in recordInputs)
        {
            var index = bindings.FindIndex(b => string.Equals(b.Name, input.Name, StringComparison.Ordinal));
            if (index < 0) continue;
            var read = ModelText.IsText(symbols[input.Name])
                ? ModelText.Of(symbols[input.Name], LengthRead(model, input.Fields)) : ShowRecord(model, input.Type, input.Fields);
            if (read is not { } record) continue;
            bindings[index] = (input.Name, record.Item1);
            cases[input.Name] = record.Item2;
        }
        var (rowIndex, rowLine) = FindFailingRow(model, goals, proof);
        var rowLabel = rowIndex >= 0
            ? $"assertion row {rowIndex + 1} (line {rowLine})"
            : "assertion";
        // A defect's model holds every row, so the defect leads instead.
        lead ??= $"{rowLabel} is falsifiable";

        var shown = bindings.Take(MaxModelBindings).ToList();
        var omitted = bindings.Count - shown.Count;

        string detail;
        if (bindings.Count == 0)
        {
            detail = $"{lead} — counter-example (no named witnesses)";
        }
        else
        {
            var joined = string.Join(", ", shown.Select(b => $"{b.Name} = {b.Value}"));
            var tail = omitted == 0
                ? string.Empty
                : $" … and {omitted} more binding{(omitted == 1 ? "" : "s")}";
            detail = $"{lead} — counter-example: {joined}{tail}";
        }

        return new DischargeResult(
            DischargeStatus.Failed, detail,
            VerificationFailureReason.ProofDisproven,
            WithRecordFields(WithCases(BuildWitness(shown, omitted), cases), model, recordFields));
    }

    private int _fieldReadMark;

    private IEnumerable<Expr> WithReads(Expr value) =>
        Leaves(_exprEncoder.FieldsReadOff(value, _fieldReadMark).Fields).Prepend(value);

    private static string? LengthRead(RemoteModel model, IReadOnlyList<SmtExprEncoder.FieldRead> reads) =>
        reads is [{ Name: "Length", Value: var length }] ? model.Eval(length) : null;

    private static (string Shown, WitnessModel Witness)? ShowValue(
        SmtExprEncoder encoder, RemoteModel model, Expr value, IReadOnlyList<SmtExprEncoder.FieldRead> reads)
    {
        var raw = model.Eval(value);
        if (raw is null) return null;
        if (ModelText.Of(raw, LengthRead(model, reads)) is { } symbol) return symbol;
        if (Readable(raw) is null) return null;
        var text = encoder.Show(model, value);
        return (text, new WitnessModel(WitnessKind.Primitive, PrimitiveValue: text));
    }

    internal static (string Text, WitnessModel? Witness) ShowCase(
        SmtExprEncoder encoder, RemoteModel model, string variant, IReadOnlyList<(string? Field, Expr Value)> readings,
        int since = int.MaxValue)
    {
        var shown = new List<(string? Field, string Value, WitnessModel Witness)>();
        foreach (var (field, value) in readings)
        {
            if (ShowValue(encoder, model, value, encoder.FieldsReadOff(value, since).Fields) is { } read)
                shown.Add((field, read.Shown, read.Witness));
        }
        if (shown.Count == 0)
            return (variant, null);
        if (shown is [{ Field: null } held])
        {
            return ($"{variant} {held.Value}", new WitnessModel(
                WitnessKind.Variant,
                VariantName: variant,
                Fields: new Dictionary<string, WitnessModel>(StringComparer.Ordinal)
                {
                    ["value"] = held.Witness,
                }));
        }
        var named = shown.Where(s => s.Field is not null).ToList();
        return (
            $"{variant} {{ {string.Join(", ", named.Select(s => $"{s.Field}: {s.Value}"))} }}",
            new WitnessModel(
                WitnessKind.Variant,
                VariantName: variant,
                Fields: named.ToDictionary(
                    s => s.Field!,
                    s => s.Witness,
                    StringComparer.Ordinal)));

    }

    private (string Text, WitnessModel Witness)? ShowRecord(
        RemoteModel model, string type, IReadOnlyList<SmtExprEncoder.FieldRead> reads)
    {
        var parts = new List<string>();
        var fields = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        foreach (var read in reads)
        {
            if (read is { Type: { } nestedType, Fields.Count: > 0 } && LengthRead(model, read.Fields) is null)
            {
                if (ShowRecord(model, nestedType, read.Fields) is { } nested)
                {
                    parts.Add($"{read.Name}: {nested.Text}");
                    fields[read.Name] = nested.Witness;
                }
                continue;
            }
            if (ShowValue(_exprEncoder, model, read.Value, read.Fields) is { } value)
            {
                parts.Add($"{read.Name}: {value.Shown}");
                fields[read.Name] = value.Witness;
            }
        }
        return parts.Count == 0
            ? null
            : ($"{type} {{ {string.Join(", ", parts)} }}", new WitnessModel(WitnessKind.Shape, Fields: fields));
    }

    internal static string? Readable(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Contains('!', StringComparison.Ordinal)
            || value.StartsWith("__", StringComparison.Ordinal))
        {
            return null;
        }
        var rendered = Z3Values.Render(value);
        if (!string.Equals(rendered, value, StringComparison.Ordinal)) return rendered;
        return value.StartsWith("(- ", StringComparison.Ordinal) && value.EndsWith(')')
            ? "-" + value[3..^1]
            : value;
    }

    private static IEnumerable<Expr> Leaves(IReadOnlyList<SmtExprEncoder.FieldRead> reads) =>
        reads.SelectMany(r => Leaves(r.Fields).Prepend(r.Value));

    private static WitnessModel? WithCases(WitnessModel? witness, Dictionary<string, WitnessModel> cases)
    {
        if (cases.Count == 0 || witness?.Fields is not { } shown) return witness;
        var fields = new Dictionary<string, WitnessModel>(shown, StringComparer.Ordinal);
        foreach (var (name, model) in cases)
        {
            if (fields.ContainsKey(name)) fields[name] = model;
        }
        return witness with { Fields = fields };
    }

    private sealed record UnionInput(string Name, IReadOnlyList<InputCase> Recognisers);

    /// <summary>A case that an input can hold: the term that is true for it, and the values it carries.</summary>
    internal sealed record InputCase(string Variant, Expr Test, IReadOnlyList<(string? Field, Expr Value)> Readings)
    {
        /// <summary>The terms the solver has to answer for before the case can be shown.</summary>
        public IEnumerable<Expr> Terms => Readings.Select(reading => reading.Value).Prepend(Test);

        public bool HeldIn(RemoteModel model) => string.Equals(model.Eval(Test), "true", StringComparison.Ordinal);
    }

    /// <param name="onlyRead">Whether to leave out what the encoded code does not read. Another value adds its checks to
    /// <see cref="SmtExprEncoder.DomainAxioms"/>, whichever case the input holds.</param>
    internal static IReadOnlyList<InputCase> CasesOf(
        Context ctx, SmtExprEncoder encoder, Expr term, string union, IReadOnlyList<EffectiveVariant> variants, bool onlyRead = false)
    {
        var mark = encoder.OverflowObligations.Count;
        var cases = variants.Select(v => new InputCase(
            v.Name, ctx.MkApp(encoder.RecogniserFor(term, union, v.Name), term), encoder.CaseReadings(term, union, v, onlyRead))).ToList();
        encoder.DropObligationsSince(mark);
        return cases;
    }

    private sealed record RecordInput(string Name, string Type, IReadOnlyList<SmtExprEncoder.FieldRead> Fields);

    private List<RecordInput> RecordInputs(BoundForall proof, Environment env, IReadOnlyList<UnionInput> unionInputs)
    {
        var inputs = new List<RecordInput>();
        var names = proof.Bindings.Select(b => b.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(n => !unionInputs.Any(u => string.Equals(u.Name, n, StringComparison.Ordinal)));
        foreach (var name in names)
        {
            if (!env.TryGet(name, out var term)) continue;
            if (_exprEncoder.FieldsReadOff(term, _fieldReadMark) is { Type: { } type, Fields.Count: > 0 } reads)
                inputs.Add(new RecordInput(name, type, reads.Fields));
        }
        return inputs;
    }

    private List<UnionInput> UnionInputs(BoundForall proof, Environment env)
    {
        var inputs = new List<UnionInput>();
        var names = proof.Bindings.Select(
            binding => (binding.Name, Type: _hir.RangeOf(binding)));
        foreach (var (name, type) in names)
        {
            if (type is null || !env.TryGet(name, out var term)) continue;
            var union = _analysis.BaseTypeName(type);
            if (_analysis.EffectiveVariantsOf(union) is not { Count: > 0 } variants) continue;
            _exprEncoder.AssertVariantDomain(term, union, variants);
            inputs.Add(new UnionInput(name, CasesOf(_ctx, _exprEncoder, term, union, variants)));
        }
        return inputs;
    }

    private List<(string Param, IReadOnlyList<string> Path, Expr Value)> EncodeRecordFields(
        BoundForall proof, Environment env)
    {
        var fields = new List<(string Param, IReadOnlyList<string> Path, Expr Value)>();
        if (!ResolveRecordWitnesses) return fields;
        var mark = _exprEncoder.OverflowObligations.Count;
        foreach (var binding in proof.Bindings)
        {
            if (_hir.RangeOf(binding) is not { } type) continue;
            CollectRecordFields(
                binding.Name,
                SynthesizedName(binding.Name, binding.Location),
                type.Head,
                [],
                env,
                fields);
        }
        _exprEncoder.DropObligationsSince(mark);
        return fields;
    }

    private void CollectRecordFields(
        string param, BoundExpr receiver, string typeName, IReadOnlyList<string> path, Environment env,
        List<(string Param, IReadOnlyList<string> Path, Expr Value)> fields)
    {
        if (path.Count > 2 || _analysis.AggregateEqualityFor(typeName) is not { } record) return;
        foreach (var (name, type) in record.FieldSignature)
        {
            var access = SynthesizedField(receiver, name);
            IReadOnlyList<string> fieldPath = [.. path, name];
            var ofParameter = _analysis.MemberDeclaredTypeRef(typeName, name) is { } written && _analysis.IsTypeParameter(written);
            if (!ofParameter && _analysis.AggregateEqualityFor(type) is not null)
            {
                CollectRecordFields(param, access, type, fieldPath, env, fields);
                continue;
            }
            try
            {
                fields.Add((param, fieldPath, Encode(access, env)));
            }
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
                // Left out: the witness of this parameter names no row.
            }
        }
    }

    private WitnessModel? WithRecordFields(
        WitnessModel? witness, RemoteModel model,
        IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields)
    {
        if (recordFields.Count == 0) return witness;
        var fields = witness?.Fields is { } shown
            ? new Dictionary<string, WitnessModel>(shown, StringComparer.Ordinal)
            : new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        foreach (var group in recordFields.GroupBy(f => f.Param, StringComparer.Ordinal))
        {
            var root = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (_, path, value) in group)
            {
                var level = root;
                for (var i = 0; i < path.Count - 1; i++)
                {
                    if (!level.TryGetValue(path[i], out var next))
                    {
                        next = new Dictionary<string, object>(StringComparer.Ordinal);
                        level[path[i]] = next;
                    }
                    level = (Dictionary<string, object>)next;
                }
                level[path[^1]] = ModelText.Of(model.Eval(value) ?? "", LengthRead(model, _exprEncoder.FieldsReadOff(value, _fieldReadMark).Fields))
                    is { } symbol ? symbol.Witness : new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _exprEncoder.Show(model, value));
            }
            fields[group.Key] = ToShape(root);
        }
        return new WitnessModel(WitnessKind.Shape, Fields: fields);

        static WitnessModel ToShape(Dictionary<string, object> level) => new(
            WitnessKind.Shape,
            Fields: level.ToDictionary(
                pair => pair.Key,
                pair => pair.Value is Dictionary<string, object> nested
                    ? ToShape(nested)
                    : (WitnessModel)pair.Value,
                StringComparer.Ordinal));
    }

    private static (int Index, int Line) FindFailingRow(
        RemoteModel model, IReadOnlyList<BoolExpr> goals, BoundForall proof)
    {
        for (int i = 0; i < goals.Count; i++)
        {
            if (string.Equals(model.Eval(goals[i]), "false", StringComparison.Ordinal))
                return (i, proof.Rows[i].Location.Line);
        }
        return (-1, 0);
    }

    /// <summary>The checks of the callees inlined since <paramref name="mark"/>, each assumed from its floor on.</summary>
    private List<GatedCheck> CalleeChecksSince(int mark)
    {
        var gated = new List<GatedCheck>();
        for (var i = mark; i < _calleeCheckAssumptions.Count; i++)
            gated.Add(new GatedCheck(_calleeCheckFloors[i], _calleeCheckAssumptions[i]));
        return gated;
    }

    private void AssumeChecks(
        IReadOnlyList<BoundCheck> checks, Environment env, List<BoolExpr> assumptions,
        List<int>? floors = null, BoolExpr? guard = null,
        List<UnsatCoreAssumption>? tracked = null,
        List<(BoundCheck Clause, Environment Frame)>? sources = null,
        BoundFunctionDecl? owner = null)
    {
        foreach (var check in checks)
        {
            var encoded = Encode(check.Condition, env);
            if (encoded is not BoolExpr b)
            {
                throw new EncoderUnknownException(
                    "`check` precondition did not encode as Boolean");
            }
            // A callee a row calls rejects with the payload where this check fails, after the checks the row has
            // passed and the callee checks before it. Its obligations come before this check's floor, so they do not
            // assume it.
            if (owner is not null)
                ReadCheckPayload(check, env, b, [.. _rowPassedChecks ?? [], .. assumptions]);
            var assumption = guard is null ? b : (BoolExpr)_ctx.MkImplies(guard, b);
            if (owner is not null) RecordFailedCheck(owner, check, assumption);
            assumptions.Add(assumption);
            tracked?.Add(new UnsatCoreAssumption(
                assumption,
                new ProofAssumption(
                    check.Label is null ? "check clause" : $"check '{check.Label}'",
                    check.Location.Line,
                    check.Location.Column)));
            floors?.Add(_exprEncoder.OverflowObligations.Count);
            // A copy: the callee body binds its locals into the same frame.
            sources?.Add((check, env.Fork()));
            if (sources is not null) _calleeCheckOwners.Add(owner?.Name ?? "");
        }
    }

    private void AssumeBindingAliasChecks(
        BoundForall proof, Environment env, List<BoolExpr> assumptions,
        List<UnsatCoreAssumption> tracked)
    {
        void AssumeFor(string name, BoundType? type)
        {
            if (type is null) return;
            if (!env.TryGet(name, out var z3Const)) return;
            var aliasEnv = new Environment();
            aliasEnv.Bind("value", z3Const);
            AssumeChecks(_hir.Checks(_analysis.AliasChecksOf(type)), aliasEnv, assumptions, tracked: tracked);
            _exprEncoder.AssumeRecordChecks(z3Const, _analysis.RecordOf(type));
        }

        foreach (var binding in proof.Bindings)
        {
            var type = _hir.RangeOf(binding);
            AssumeFor(binding.Name, type?.Bind(_analysis));
        }
    }

    private sealed record RowSlotLandingCheck(
        BoolExpr Term,
        ProofAssumption Evidence,
        int ObligationStart,
        int ObligationEnd);

    private List<RowSlotLandingCheck> EncodeRowSlotLandingChecks(
        BoundParameter parameter,
        Expr input,
        Environment callEnv,
        bool tolerateUnknownChecks)
    {
        var encoded = new List<RowSlotLandingCheck>();
        if (BindTypeOf(parameter.Type) is not { } bound)
        {
            if (tolerateUnknownChecks)
                return encoded;
            throw new EncoderUnknownException($"the type of parameter `{parameter.Name}` does not bind");
        }
        var aliasEnv = new Environment();
        aliasEnv.Bind("value", input);
        var aliasChecks = _analysis.AliasDeclarationsOf(bound)
            .Reverse()
            .SelectMany(declaration => _hir.Declaring(declaration.Module).Declaration<BoundTypeAliasDecl>(declaration.Name)?.Checks ?? ImmutableArray<BoundCheck>.Empty);
        foreach (var check in aliasChecks)
        {
            var mark = _exprEncoder.OverflowObligations.Count;
            var stated = new List<BoolExpr>();
            try
            {
                AssumeChecks([check], aliasEnv, stated);
            }
            catch (Exception ex) when (tolerateUnknownChecks && ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                _exprEncoder.LeaveOutCheck(bound.Name.Format(), ex.Message);
                _exprEncoder.DropObligationsSince(mark);
                continue;
            }
            var end = _exprEncoder.OverflowObligations.Count;
            encoded.AddRange(stated.Select(term => new RowSlotLandingCheck(
                term,
                new ProofAssumption(
                    check.Label is null ? "check clause" : $"check '{check.Label}'",
                    check.Location.Line,
                    check.Location.Column),
                mark,
                end)));
        }

        var recordChecks = new List<RecordCheckAssumption>();
        var recordMark = _exprEncoder.OverflowObligations.Count;
        try
        {
            AssumeRecordChecks(
                SynthesizedName(parameter.Name, parameter.Location),
                bound,
                callEnv,
                recordChecks,
                depth: 0,
                includeNested: true,
                tolerateUnknownChecks: tolerateUnknownChecks,
                preserveCheckObligations: true);
        }
        catch (Exception ex) when (tolerateUnknownChecks && ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
        {
            _exprEncoder.LeaveOutCheck(bound.Name.Format(), ex.Message);
            _exprEncoder.DropObligationsSince(recordMark);
            recordChecks.Clear();
        }
        foreach (var check in recordChecks)
            encoded.Add(new RowSlotLandingCheck(
                check.Term,
                new ProofAssumption(
                    $"check of `{check.TypeName}`",
                    parameter.Location.Line,
                    parameter.Location.Column),
                check.ObligationStart,
                check.ObligationEnd));
        return encoded;
    }

    private void AssumeRowSlotLandingChecks(
        BoundParameter parameter,
        Expr input,
        Environment callEnv,
        List<BoolExpr> assumptions,
        List<UnsatCoreAssumption> tracked,
        List<DefectRegion> regions)
    {
        var calleeMark = _calleeCheckAssumptions.Count;
        foreach (var check in EncodeRowSlotLandingChecks(
                     parameter,
                     input,
                     callEnv,
                     tolerateUnknownChecks: true))
        {
            var earlier = new List<BoolExpr>(assumptions);
            assumptions.Add(check.Term);
            tracked.Add(new UnsatCoreAssumption(
                check.Term,
                check.Evidence));
            if (check.ObligationStart != check.ObligationEnd)
                regions.Add(new DefectRegion(
                    check.ObligationStart,
                    check.ObligationEnd,
                    earlier,
                    CalleeChecksSince(calleeMark)));
        }
    }

    /// <summary>A row input and the parameter it fills.</summary>
    private sealed record ParameterInput(BoundExpr Input, string Name);

    private static EncoderRefusalException CapabilityRefusal() =>
        new EncoderRefusalException(
            "capability-bearing verify rows are not encoded", VerificationFailureReason.RefusedOperator);

    private List<ParameterInput> ParameterInputsOf(BoundVerifyRow assertion)
    {
        var paramCount = Function.Parameters.Length;
        var rowInputs = assertion.InputsBySlot().ToList();
        if (rowInputs.Any(input => input.Slot!.Kind == BoundRowSlotKind.Capability))
        {
            throw CapabilityRefusal();
        }
        var typedInputs = rowInputs
            .Where(input => input.Slot!.Kind == BoundRowSlotKind.Parameter)
            .Select(input => new ParameterInput(WrittenValue(input), input.Slot!.Name))
            .ToList();
        var parameterInputs = assertion.Inputs.Length == paramCount
            && (TransitionClaimFunctions.IsHidden(Function.Name) || typedInputs.Count == 0)
                ? assertion.Inputs.Select((input, index) => new ParameterInput(input.Value, Function.Parameters[index].Name)).ToList()
                : typedInputs;
        if (parameterInputs.Count != paramCount)
        {
            throw new EncoderUnknownException(
                $"assertion tuple has {parameterInputs.Count} parameter input(s) but function expects {paramCount}");
        }
        return parameterInputs;
    }

    private RowEncoding EncodeAssertion(BoundVerifyRow assertion, Environment env)
    {
        if (assertion.Expectation.Law is { } law)
            return EncodeLaw(assertion, law, env);
        var parameterInputs = ParameterInputsOf(assertion);

        var regions = new List<DefectRegion>();
        var empty = System.Array.Empty<BoolExpr>();

        var calleeMark = _calleeCheckAssumptions.Count;
        var landingPreconditions = new List<BoolExpr>();
        var trackedLandingPreconditions = new List<UnsatCoreAssumption>();

        var callEnv = new Environment();
        foreach (var parameterInput in parameterInputs)
        {
            var parameter = Function.Parameters.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, parameterInput.Name, StringComparison.Ordinal))
                ?? throw new EncoderUnknownException($"row input names no parameter `{parameterInput.Name}`");
            // The inputs run in slot order, so an input runs where the slot checks of the inputs before it hold.
            var inputStart = _exprEncoder.OverflowObligations.Count;
            var earlierSlots = new List<BoolExpr>(landingPreconditions);
            var inputSlot = BaseTypeNameOf(parameter.Type);
            Expr inputExpr;
            _rowPassedChecks = earlierSlots;
            try { inputExpr = Encode(parameterInput.Input, env, inputSlot); }
            finally { _rowPassedChecks = null; }
            RefuseSlotMismatch(inputExpr, parameter, $"row input `{parameter.Name}`", parameterInput.Input);
            BindIntoSlot(inputExpr, ScopeTypeOf(parameter.Type), parameter.Name);
            callEnv.Bind(parameter.Name, inputExpr);
            regions.Add(new DefectRegion(
                inputStart,
                _exprEncoder.OverflowObligations.Count,
                earlierSlots,
                CalleeChecksSince(calleeMark)));
            AssumeRowSlotLandingChecks(
                parameter,
                inputExpr,
                callEnv,
                landingPreconditions,
                trackedLandingPreconditions,
                regions);
        }
        var inputCalleeEnd = _calleeCheckAssumptions.Count;
        _claimingRejection = assertion.Expectation.ObservesRejection;
        if (_claimingRejection) _rejectionArms = [];
        var rowPreconditions = new List<BoolExpr>(landingPreconditions);
        var trackedRowPreconditions = new List<UnsatCoreAssumption>(trackedLandingPreconditions);
        foreach (var check in Function.Checks)
        {
            var earlier = new List<BoolExpr>(rowPreconditions);
            var cStart = _exprEncoder.OverflowObligations.Count;
            BoolExpr b;
            _rowPassedChecks = earlier;
            try
            {
                b = Encode(check.Condition, callEnv) as BoolExpr
                    ?? throw new EncoderUnknownException("`check` precondition did not encode as Boolean");
                regions.Add(new DefectRegion(
                    cStart, _exprEncoder.OverflowObligations.Count, earlier, CalleeChecksSince(calleeMark)));
                var payloadStart = _exprEncoder.OverflowObligations.Count;
                ReadCheckPayload(check, callEnv, b, [.. earlier, .. _calleeCheckAssumptions.Skip(calleeMark)]);
                regions.Add(new DefectRegion(
                    payloadStart, _exprEncoder.OverflowObligations.Count, earlier, CalleeChecksSince(calleeMark)));
            }
            finally
            {
                _rowPassedChecks = null;
            }
            RecordFailedCheck(Function, check, b);
            rowPreconditions.Add(b);
            trackedRowPreconditions.Add(new UnsatCoreAssumption(
                b,
                new ProofAssumption(
                    check.Label is null ? "check clause" : $"check '{check.Label}'",
                    check.Location.Line,
                    check.Location.Column)));
        }

        var passedRowChecks = new List<BoolExpr>(rowPreconditions);
        var bodyStart = _exprEncoder.OverflowObligations.Count;
        var rejecting = Rejecting(Function);
        if (!_claimingRejection) _rejectionArms = rejecting ? [] : null;
        var compares = CompareCalleeRejections && rejecting;
        var ownRejections = new List<BodyRejection>();
        if (compares) _bodyRejections = ownRejections;
        _modelledLandings.Clear();
        Expr lhsValue;
        List<(BoolExpr When, string? Kind)> arms;
        _rowPassedChecks = passedRowChecks;
        try
        {
            lhsValue = EncodeFunctionBody(Function, callEnv, needsValue: !_claimingRejection);
            arms = _rejectionArms ?? [];
        }
        finally
        {
            _claimingRejection = false;
            _rejectionArms = null;
            _bodyRejections = null;
            _rowPassedChecks = null;
        }
        BoolExpr? eventsHold = null;
        if (assertion.Expectation.Rejects is null && (!Function.CommandEvents.IsEmpty || assertion.Expectation.Emits is not null))
        {
            _rowPassedChecks = passedRowChecks;
            try { eventsHold = EncodeCommandEvents(assertion.Expectation.Emits, callEnv, env); }
            finally { _rowPassedChecks = null; }
        }
        var bodyCalleeEnd = _calleeCheckAssumptions.Count;
        regions.Add(new DefectRegion(
            bodyStart, _exprEncoder.OverflowObligations.Count, passedRowChecks, CalleeChecksSince(calleeMark)));

        var expectation = assertion.Expectation;
        if (expectation.ObservesRejection)
            return EncodeRejectsRow(
                assertion,
                expectation.Rejects,
                arms,
                calleeMark,
                inputCalleeEnd,
                landingPreconditions,
                trackedLandingPreconditions,
                regions);
        Expr? rhsValue = null;
        BoolExpr? patternComparison = null;
        if (expectation.PatternItems is { Length: > 0 } items && !CompareCalleeRejections)
        {
            var patternStart = _exprEncoder.OverflowObligations.Count;
            _inRowPattern = true;
            _rowPassedChecks = passedRowChecks;
            try
            {
                patternComparison = EncodePattern(items, lhsValue, env);
            }
            finally
            {
                _inRowPattern = false;
                _rowPassedChecks = null;
            }
            regions.Add(new DefectRegion(
                patternStart, _exprEncoder.OverflowObligations.Count, passedRowChecks, CalleeChecksSince(calleeMark)));
        }
        else
        {
            if (expectation.Equality is null)
            {
                throw new EncoderUnknownException("expectation has no comparable value");
            }

            var rhsStart = _exprEncoder.OverflowObligations.Count;
            // A row's expected value runs after its inputs, on an input where the function returns.
            _rowPassedChecks = passedRowChecks;
            var candidateRejections = new List<BodyRejection>();
            if (compares)
            {
                _rejectionArms = [];
                _bodyRejections = candidateRejections;
            }
            try
            {
                rhsValue = Encode(
                    expectation.Equality, env,
                    BaseTypeNameOf(Function.ReturnType));
            }
            finally
            {
                _rowPassedChecks = null;
                if (compares) _rejectionArms = null;
                _bodyRejections = null;
            }
            regions.Add(new DefectRegion(
                rhsStart, _exprEncoder.OverflowObligations.Count, passedRowChecks, CalleeChecksSince(calleeMark)));

            if (CompareCalleeRejections)
                return CompareCalls(
                    assertion, calleeMark, bodyCalleeEnd, lhsValue, rhsValue,
                    rowPreconditions, trackedRowPreconditions, regions, ownRejections, candidateRejections);
        }

        if (_calleeCheckAssumptions.Count > calleeMark)
        {
            rowPreconditions.AddRange(
                _calleeCheckAssumptions.GetRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark));
            _calleeCheckAssumptions.RemoveRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark);
            _calleeCheckFloors.RemoveRange(calleeMark, _calleeCheckFloors.Count - calleeMark);
            _calleeCheckSources.RemoveRange(calleeMark, _calleeCheckSources.Count - calleeMark);
            _calleeCheckOwners.RemoveRange(calleeMark, _calleeCheckOwners.Count - calleeMark);
            trackedRowPreconditions.AddRange(
                _calleeCheckEvidence.GetRange(calleeMark, _calleeCheckEvidence.Count - calleeMark));
            _calleeCheckEvidence.RemoveRange(calleeMark, _calleeCheckEvidence.Count - calleeMark);
        }

        var comparison = patternComparison ?? BuildComparison(lhsValue, rhsValue!, expectation.Comparison);
        if (eventsHold is not null) comparison = _ctx.MkAnd(comparison, eventsHold);
        BoolExpr? bodyRejects = arms.Count > 0 ? Disjoin(arms.Select(arm => arm.When)) : null;
        if (bodyRejects is not null)
            comparison = _ctx.MkImplies(_ctx.MkNot(bodyRejects), comparison);
        var goal = rowPreconditions.Count switch
        {
            0 => comparison,
            1 => _ctx.MkImplies(rowPreconditions[0], comparison),
            _ => _ctx.MkImplies(_ctx.MkAnd(rowPreconditions.ToArray()), comparison),
        };
        return new RowEncoding(
            goal,
            comparison,
            rowPreconditions,
            trackedRowPreconditions,
            assertion.Location.Line,
            assertion.Location.Column,
            regions,
            bodyRejects);
    }

    /// <summary>An <c>assert</c> law: its condition, where each call of the function inside it runs as the
    /// <c>where</c> clause's calls do. A binding on which a call rejects says nothing about the law, as a binding on
    /// which a row's call rejects says nothing about the row.</summary>
    private RowEncoding EncodeLaw(BoundVerifyRow assertion, BoundExpr law, Environment env)
    {
        if (CompareCalleeRejections)
            throw new EncoderUnknownException("an `assert` law is not a comparison of two calls");
        var calleeMark = _calleeCheckAssumptions.Count;
        var start = _exprEncoder.OverflowObligations.Count;
        var arms = new List<(BoolExpr When, string? Kind)>();
        _rejectionArms = arms;
        _modelledLandings.Clear();
        BoolExpr condition;
        try
        {
            condition = Encode(law, env) as BoolExpr
                ?? throw new EncoderUnknownException("an `assert` law did not encode as Boolean");
        }
        finally
        {
            _rejectionArms = null;
        }
        var regions = new List<DefectRegion>
        {
            new(start, _exprEncoder.OverflowObligations.Count, [], CalleeChecksSince(calleeMark)),
        };

        var rowPreconditions = new List<BoolExpr>();
        var trackedRowPreconditions = new List<UnsatCoreAssumption>();
        if (_calleeCheckAssumptions.Count > calleeMark)
        {
            rowPreconditions.AddRange(
                _calleeCheckAssumptions.GetRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark));
            _calleeCheckAssumptions.RemoveRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark);
            _calleeCheckFloors.RemoveRange(calleeMark, _calleeCheckFloors.Count - calleeMark);
            _calleeCheckSources.RemoveRange(calleeMark, _calleeCheckSources.Count - calleeMark);
            _calleeCheckOwners.RemoveRange(calleeMark, _calleeCheckOwners.Count - calleeMark);
            trackedRowPreconditions.AddRange(
                _calleeCheckEvidence.GetRange(calleeMark, _calleeCheckEvidence.Count - calleeMark));
            _calleeCheckEvidence.RemoveRange(calleeMark, _calleeCheckEvidence.Count - calleeMark);
        }

        BoolExpr? rejects = arms.Count > 0 ? Disjoin(arms.Select(arm => arm.When)) : null;
        var holds = rejects is null ? condition : _ctx.MkImplies(_ctx.MkNot(rejects), condition);
        var goal = rowPreconditions.Count switch
        {
            0 => holds,
            1 => _ctx.MkImplies(rowPreconditions[0], holds),
            _ => _ctx.MkImplies(_ctx.MkAnd(rowPreconditions.ToArray()), holds),
        };
        return new RowEncoding(
            goal,
            holds,
            rowPreconditions,
            trackedRowPreconditions,
            assertion.Location.Line,
            assertion.Location.Column,
            regions,
            rejects);
    }

    private string? RejectionKindOf(BoundFunctionDecl owner, BoundExpr error) =>
        TransitionClaimFunctions.IsClaimFunction(owner) ? TransitionClaimFunctions.RejectionKindOf(error)
            : RejectionForms.Resolve(error) is { } form ? KindIn(ChannelsOf(owner), form, ScopeOf(owner))?.Identity : null;

    // Evaluate the payload first. A call in it can reject before the enclosing check does.
    private void RecordFailedCheck(BoundFunctionDecl owner, BoundCheck check, BoolExpr holds)
    {
        if (_claimingRejection)
            _rejectionArms!.Add((_ctx.MkNot(holds), RejectionKindOf(owner, check.Rejects)));
    }

    private RowEncoding EncodeRejectsRow(
        BoundVerifyRow assertion,
        BoundExpr? rejected,
        List<(BoolExpr When, string? Kind)> arms,
        int calleeMark,
        int inputCalleeEnd,
        List<BoolExpr> landingPreconditions,
        IReadOnlyList<UnsatCoreAssumption> trackedLandingPreconditions,
        List<DefectRegion> regions)
    {
        if (CompareCalleeRejections)
            throw new EncoderUnknownException("a `rejects` row is not a comparison of two calls");
        if (assertion.Expectation.RejectsForm is { HasPayload: true })
            throw new EncoderUnknownException("the `rejects` row states a payload, which the SMT tier does not compare");
        var wanted = rejected is null ? null : RejectionKindOf(Function, rejected);
        if (rejected is not null && wanted is null)
            throw new EncoderUnknownException("the `rejects` row names a rejection the function's clause does not carry");

        if (rejected is not null && arms.Any(arm => arm.Kind is null))
            throw new EncoderUnknownException("a rejection has a computed kind this tier cannot identify");
        var first = new List<BoolExpr>();
        BoolExpr earlier = _ctx.MkFalse();
        foreach (var arm in arms)
        {
            if (string.Equals(arm.Kind, wanted, StringComparison.Ordinal))
                first.Add(_ctx.MkAnd(_ctx.MkNot(earlier), arm.When));
            earlier = _ctx.MkOr(earlier, arm.When);
        }
        var comparison = assertion.Expectation.NeverRejects ? _ctx.MkNot(earlier) : Disjoin(first);

        var preconditions = new List<BoolExpr>(landingPreconditions);
        var tracked = new List<UnsatCoreAssumption>(trackedLandingPreconditions);
        // Input expressions must return before the subject can run. Its own callees can reject the subject.
        preconditions.AddRange(_calleeCheckAssumptions.GetRange(calleeMark, inputCalleeEnd - calleeMark));
        tracked.AddRange(_calleeCheckEvidence.GetRange(calleeMark, inputCalleeEnd - calleeMark));
        if (_calleeCheckAssumptions.Count > calleeMark)
        {
            _calleeCheckAssumptions.RemoveRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark);
            _calleeCheckFloors.RemoveRange(calleeMark, _calleeCheckFloors.Count - calleeMark);
            _calleeCheckSources.RemoveRange(calleeMark, _calleeCheckSources.Count - calleeMark);
            _calleeCheckOwners.RemoveRange(calleeMark, _calleeCheckOwners.Count - calleeMark);
            _calleeCheckEvidence.RemoveRange(calleeMark, _calleeCheckEvidence.Count - calleeMark);
        }
        var goal = preconditions.Count == 0
            ? comparison
            : _ctx.MkImplies(Conjoin(preconditions), comparison);
        return new RowEncoding(
            goal,
            comparison,
            preconditions,
            tracked,
            assertion.Location.Line,
            assertion.Location.Column,
            regions);
    }

    private BoolExpr Disjoin(IEnumerable<BoolExpr> terms)
    {
        var list = terms.ToList();
        return list.Count switch
        {
            0 => _ctx.MkFalse(),
            1 => list[0],
            _ => _ctx.MkOr(list.ToArray()),
        };
    }

    private BoolExpr? EncodeCommandEvents(ImmutableArray<BoundExpr>? expected, Environment inputs, Environment bindings)
    {
        if (Function.CommandEvents.IsEmpty)
            throw new EncoderUnknownException("only command arrows have a static event list");
        var wanted = expected?.Select(value => Event(value, bindings)).ToArray() ?? [];
        var remaining = _ctx.MkTrue();
        var holds = _ctx.MkFalse();
        foreach (var (when, events) in Function.CommandEvents)
        {
            _exprEncoder.PushPathGuard(remaining);
            BoolExpr guard;
            try { guard = (BoolExpr)Encode(when, inputs); }
            finally { _exprEncoder.PopPathGuard(); }
            var selected = _ctx.MkAnd(remaining, guard);
            _exprEncoder.PushPathGuard(selected);
            try
            {
                var matches = events.Length == wanted.Length ? selected : _ctx.MkFalse();
                for (var i = 0; i < events.Length; i++)
                {
                    if (expected is null)
                    {
                        _ = Encode(events[i], inputs);
                        continue;
                    }
                    var (owner, actual) = Event(events[i], inputs);
                    if (i >= wanted.Length || owner != wanted[i].Owner)
                        matches = _ctx.MkFalse();
                    else
                        matches = _ctx.MkAnd(matches, _ctx.MkEq(actual, wanted[i].Value));
                }
                holds = _ctx.MkOr(holds, matches);
            }
            finally { _exprEncoder.PopPathGuard(); }
            remaining = _ctx.MkAnd(remaining, _ctx.MkNot(guard));
        }
        return expected is null ? null : holds;

        (string Owner, Expr Value) Event(BoundExpr expression, Environment env)
        {
            var value = HirBinder.Unwrap(expression);
            if (value.Type is not { } type || _analysis.ResolveBaseType(type)?.Base is not { } union
                || union.TypeArguments.Count > 0 || union.Identity is not BoundTypeIdentity.Declared id
                || id.ModuleName != _hir.Name || value is BoundRecord { Items.IsEmpty: false })
                throw new EncoderRefusalException("a generic, imported or pattern event payload requires sampling", VerificationFailureReason.RefusedOperator);
            if (value is not BoundPath { Symbol: BoundVariantSymbol }
                && PayloadCaseConstruction.Of(value, _analysis.EffectiveVariantsOf,
                    PayloadCaseConstruction.TableUnionOf(_hir), PayloadCaseConstruction.CallsOf(_analysis)) is null)
                throw new EncoderRefusalException("an event without a complete case construction requires sampling", VerificationFailureReason.RefusedOperator);
            return (id.Name, Encode(value, env, id.Name));
        }
    }

    private BoolExpr EncodePattern(IReadOnlyList<BoundExpectationItem> items, Expr result, Environment env)
    {
        var resultType = BaseTypeNameOf(Function.ReturnType);
        var conjuncts = new List<BoolExpr>(items.Count);
        foreach (var item in items)
        {
            if (item.Field is { } field)
            {
                var (term, type) = (result, resultType);
                foreach (var segment in field.Path)
                {
                    term = _exprEncoder.Project(term, segment);
                    type = type is null ? null : _analysis.MemberBaseTypeName(type, segment);
                }
                var value = Encode(field.Value, env, type);
                conjuncts.Add(_exprEncoder.Equate(term, value, type));
            }
            else if (item.Predicate is { } predicate)
            {
                var scope = new Dictionary<string, Expr>(env.Table, StringComparer.Ordinal);
                if (ScalarMemberPatterns.IsScalar(resultType))
                    scope["value"] = result;
                if (resultType is not null && _analysis.AggregateEqualityFor(resultType) is { } record)
                    foreach (var name in record.DeclaredFields)
                        scope[name] = _exprEncoder.Project(result, name);
                if (Encode(predicate, Environment.Wrap(scope)) is not BoolExpr holds)
                    throw new EncoderUnknownException("an `is { … }` predicate did not encode as Boolean");
                conjuncts.Add(holds);
            }
        }
        if (conjuncts.Count == 0)
            throw new EncoderUnknownException("an `is { … }` row states nothing the encoder reads");
        return conjuncts.Count == 1 ? conjuncts[0] : _ctx.MkAnd(conjuncts.ToArray());
    }

    private RowEncoding CompareCalls(
        BoundVerifyRow assertion,
        int calleeMark,
        int bodyCalleeEnd,
        Expr lhsValue,
        Expr rhsValue,
        List<BoolExpr> ownChecks,
        List<UnsatCoreAssumption> trackedOwnChecks,
        List<DefectRegion> regions,
        List<BodyRejection> leftRejections,
        List<BodyRejection> rightRejections)
    {
        var end = _calleeCheckAssumptions.Count;
        var leftChecks = _calleeCheckAssumptions.GetRange(calleeMark, bodyCalleeEnd - calleeMark);
        var rightChecks = _calleeCheckAssumptions.GetRange(bodyCalleeEnd, end - bodyCalleeEnd);
        var leftSources = _calleeCheckSources.GetRange(calleeMark, bodyCalleeEnd - calleeMark);
        var rightSources = _calleeCheckSources.GetRange(bodyCalleeEnd, end - bodyCalleeEnd);
        var rightFloors = _calleeCheckFloors.GetRange(bodyCalleeEnd, end - bodyCalleeEnd);
        var leftOwners = _calleeCheckOwners.GetRange(calleeMark, bodyCalleeEnd - calleeMark);
        var rightGated = Enumerable.Range(bodyCalleeEnd, end - bodyCalleeEnd)
            .Select(i => new GatedCheck(_calleeCheckFloors[i], _calleeCheckAssumptions[i]))
            .ToList();
        _calleeCheckAssumptions.RemoveRange(calleeMark, end - calleeMark);
        _calleeCheckFloors.RemoveRange(calleeMark, _calleeCheckFloors.Count - calleeMark);
        _calleeCheckEvidence.RemoveRange(calleeMark, _calleeCheckEvidence.Count - calleeMark);
        _calleeCheckSources.RemoveRange(calleeMark, _calleeCheckSources.Count - calleeMark);
        _calleeCheckOwners.RemoveRange(calleeMark, _calleeCheckOwners.Count - calleeMark);

        var own = rightChecks.Count - leftChecks.Count;
        if (own < 0
            || leftSources.Zip(rightSources.Skip(own)).Any(p => p.First.Clause.Location != p.Second.Clause.Location))
        {
            throw new EncoderUnknownException(
                "the two sides inline different callee checks, so their rejections cannot be compared");
        }

        var comparison = BuildComparison(lhsValue, rhsValue, assertion.Expectation.Comparison, everyField: true);
        BoolExpr rightPassed = Conjoin(rightChecks.GetRange(0, own));
        var conjuncts = new List<BoolExpr> { rightPassed };
        BoolExpr leftPassed = _ctx.MkTrue();
        var leftFirst = new BoolExpr[leftChecks.Count];
        var rightFirst = new BoolExpr[leftChecks.Count];
        for (var k = 0; k < leftChecks.Count; k++)
        {
            leftFirst[k] = _ctx.MkAnd(leftPassed, _ctx.MkNot(leftChecks[k]));
            rightFirst[k] = _ctx.MkAnd(rightPassed, _ctx.MkNot(rightChecks[own + k]));
            leftPassed = _ctx.MkAnd(leftPassed, leftChecks[k]);
            rightPassed = _ctx.MkAnd(rightPassed, rightChecks[own + k]);
        }
        var rejections = leftSources.Select((source, k) => CalleeRejection(source.Clause, leftOwners[k], k)).ToList();
        foreach (var group in Enumerable.Range(0, leftChecks.Count).GroupBy(k => rejections[k].Key, StringComparer.Ordinal))
        {
            var members = group.ToList();
            var leftFails = Disjoin(members.Select(k => leftFirst[k]));
            var rightFails = Disjoin(members.Select(k => rightFirst[k]));
            conjuncts.Add(_ctx.MkIff(leftFails, rightFails));
            var leftPayloads = members.Select(k => (leftFirst[k], rejections[k].Payload, leftSources[k].Frame)).ToList();
            var rightPayloads = members.Select(k => (rightFirst[k], rejections[k].Payload, rightSources[own + k].Frame)).ToList();
            if (SamePayload(rejections[members[0]].Kind, leftPayloads, rightPayloads) is { } samePayload)
                conjuncts.Add(_ctx.MkImplies(_ctx.MkAnd(leftFails, rightFails), samePayload));
        }
        if (leftRejections.Count > 0 || rightRejections.Count > 0)
        {
            if (leftChecks.Count > 0)
                throw new EncoderUnknownException(
                    "the body rejects and calls a function with checks, and a comparison of two calls does not order the two");
            conjuncts.AddRange(SameRejections(leftRejections, rightRejections));
            leftPassed = _ctx.MkNot(Disjoin(leftRejections.Select(rejection => rejection.When)));
            rightPassed = _ctx.MkNot(Disjoin(rightRejections.Select(rejection => rejection.When)));
        }
        conjuncts.Add(_ctx.MkImplies(_ctx.MkAnd(leftPassed, rightPassed), comparison));
        var agree = Conjoin(conjuncts);
        var leftRegion = regions[^2];
        var rightRegion = regions[^1] with { Gated = rightGated };
        var leftFaults = Faults(leftRegion);
        var rightBody = rightRegion with { Start = own == 0 ? rightRegion.Start : rightFloors[own - 1] };
        var rightFaults = Faults(rightBody);
        var bothSafe = _ctx.MkNot(_ctx.MkOr(leftFaults, rightFaults));
        agree = _ctx.MkAnd(
            _ctx.MkIff(leftFaults, rightFaults),
            _ctx.MkImplies(bothSafe, agree));
        regions[^2] = leftRegion with { Extra = leftRegion.Extra.Append(bothSafe).ToList() };
        regions[^1] = rightRegion with { Extra = rightRegion.Extra.Append(bothSafe).ToList() };
        var goal = ownChecks.Count == 0 ? agree : _ctx.MkImplies(Conjoin(ownChecks), agree);
        return new RowEncoding(
            goal,
            agree,
            ownChecks,
            trackedOwnChecks,
            assertion.Location.Line,
            assertion.Location.Column,
            regions);
    }

    /// <summary>What two bodies agree on when they leave with the same rejections: each kind on the same inputs, with
    /// equal payload values.</summary>
    private IEnumerable<BoolExpr> SameRejections(List<BodyRejection> left, List<BodyRejection> right)
    {
        if (left.Concat(right).Any(rejection => rejection.Kind is null))
            throw new EncoderUnknownException("a rejection has a computed kind this tier cannot identify");
        var leftFirst = First(left);
        var rightFirst = First(right);
        foreach (var kind in left.Concat(right).Select(rejection => rejection.Kind!)
            .GroupBy(kind => kind.Identity, StringComparer.Ordinal).Select(group => group.First()))
        {
            var (ofLeft, ofRight) = (Of(leftFirst), Of(rightFirst));
            var leftFails = Disjoin(ofLeft.Select(failure => failure.First));
            var rightFails = Disjoin(ofRight.Select(failure => failure.First));
            yield return _ctx.MkIff(leftFails, rightFails);
            if (ofLeft.Count > 0 && ofRight.Count > 0 && SamePayload(kind, ofLeft, ofRight) is { } samePayload)
                yield return _ctx.MkImplies(_ctx.MkAnd(leftFails, rightFails), samePayload);

            List<(BoolExpr First, IReadOnlyList<BoundExpr> Payload, Environment Frame)> Of(
                List<(BoolExpr First, BodyRejection Rejection)> rejections) =>
                [.. rejections.Where(entry => entry.Rejection.Kind!.Identity == kind.Identity)
                    .Select(entry => (entry.First, entry.Rejection.Payload, entry.Rejection.Frame))];
        }

        List<(BoolExpr First, BodyRejection Rejection)> First(List<BodyRejection> rejections)
        {
            BoolExpr earlier = _ctx.MkFalse();
            var first = new List<(BoolExpr, BodyRejection)>();
            foreach (var rejection in rejections)
            {
                first.Add((_ctx.MkAnd(_ctx.MkNot(earlier), rejection.When), rejection));
                earlier = _ctx.MkOr(earlier, rejection.When);
            }
            return first;
        }
    }

    private BoolExpr Faults(DefectRegion region)
    {
        var faults = new List<BoolExpr>();
        for (var i = region.Start; i < region.End; i++)
        {
            var obligation = _exprEncoder.OverflowObligations[i];
            var reached = region.Extra.Concat(region.Gated
                .Where(check => i >= check.Floor).Select(check => check.Condition)).ToList();
            faults.Add(_ctx.MkAnd(Conjoin(reached), _ctx.MkNot(_exprEncoder.InRange(obligation))));
        }
        return Disjoin(faults);
    }

    private (string Key, RejectionKind? Kind, IReadOnlyList<BoundExpr> Payload) CalleeRejection(
        BoundCheck check, string owner, int position)
    {
        if (check.RejectionForm is not { } form)
            return ($"#{position}", null, []);
        var kind = TryGetCallee(owner, out var callee)
            ? KindIn(ChannelsOf(callee), form, ScopeOf(callee))
            : null;
        if (kind is null)
        {
            IReadOnlyList<SyntaxView> rawPayload = form.PositionalPayload
                ?? (IReadOnlyList<SyntaxView>?)form.NamedPayload?.Select(a => a.Value).OfType<SyntaxView>().ToList()
                ?? [];
            return ($"#{position}", null, [.. rawPayload.Select(p => _hir.Owning(p).Bind(p))]);
        }
        var payload = RejectionForms.PayloadOf(form, kind)
            ?? throw new EncoderUnknownException("a callee's rejection does not write one payload value per field");
        return (kind.Identity, kind, [.. payload.Select(p => _hir.Owning(p).Bind(p))]);
    }

    private BoolExpr? SamePayload(
        RejectionKind? kind,
        IReadOnlyList<(BoolExpr First, IReadOnlyList<BoundExpr> Payload, Environment Frame)> left,
        IReadOnlyList<(BoolExpr First, IReadOnlyList<BoundExpr> Payload, Environment Frame)> right)
    {
        var fieldCount = left[0].Payload.Count;
        if (fieldCount == 0) return null;
        var obligations = _exprEncoder.OverflowObligations.Count;
        var checks = _calleeCheckAssumptions.Count;
        var leftValues = left.Select(failure => failure.Payload.Select(value => Encode(value, failure.Frame)).ToList()).ToList();
        var rightValues = right.Select(failure => failure.Payload.Select(value => Encode(value, failure.Frame)).ToList()).ToList();
        if (_exprEncoder.OverflowObligations.Count != obligations || _calleeCheckAssumptions.Count != checks)
            throw new EncoderUnknownException("a callee's rejection payload computes, so the two cannot be compared");
        var equalities = new List<BoolExpr>();
        for (var i = 0; i < fieldCount; i++)
        {
            var field = i;
            var all = leftValues.Concat(rightValues).Select(values => values[field]).ToList();
            var widen = all.Any(value => value is RealExpr) && all.Any(value => value is IntExpr);
            Expr Widened(Expr value) => widen && value is IntExpr integer ? _ctx.MkInt2Real(integer) : value;
            if (all.Select(Widened).Any(value => !value.Sort.Equals(Widened(all[0]).Sort)))
                throw new EncoderUnknownException("a callee's rejection payload did not encode");
            var declared = kind is null ? null : _analysis.BaseTypeName(kind.Variant.Fields[field].Type);
            equalities.Add(_exprEncoder.Equate(
                FirstFailurePayload(left, leftValues, field, Widened),
                FirstFailurePayload(right, rightValues, field, Widened),
                declared, everyField: true));
        }
        return Conjoin(equalities);
    }

    private Expr FirstFailurePayload(
        IReadOnlyList<(BoolExpr First, IReadOnlyList<BoundExpr> Payload, Environment Frame)> failures,
        List<List<Expr>> values, int field, Func<Expr, Expr> widened)
    {
        var selected = widened(values[^1][field]);
        for (var k = failures.Count - 2; k >= 0; k--)
            selected = _ctx.MkITE(failures[k].First, widened(values[k][field]), selected);
        return selected;
    }

    private BoolExpr Conjoin(List<BoolExpr> conditions) => conditions.Count switch
    {
        0 => _ctx.MkTrue(),
        1 => conditions[0],
        _ => _ctx.MkAnd(conditions.ToArray()),
    };

    private void RefuseSlotMismatch(Expr written, BoundParameter slot, string what, BoundExpr? source = null) =>
        RefuseSlotMismatch(written, slot.Type, $"parameter `{slot.Name}`", what, source);

    private void RefuseSlotMismatch(
        Expr written, BoundTypeRef slotType, string slotDescription, string what, BoundExpr? source = null)
    {
        var slotBase = BaseTypeNameOf(slotType);
        var slotIsTimeline = SmtTypeMapping.IsTimelineName(slotBase);
        var writtenBase = source is null ? _exprEncoder.BaseTypeOf(written)
            : BuiltInBaseOf(source) ?? _exprEncoder.BaseTypeOf(written);

        if (writtenBase is not null
            && Trulic.Compiler.Analysis.Binding.ConversionLattice.Governs(writtenBase, slotBase)
            && !Trulic.Compiler.Analysis.Binding.ConversionLattice.Accepts(writtenBase, slotBase))
            throw new EncoderRefusalException(
                $"{what} is `{writtenBase}` and {slotDescription} requires `{slotBase}`; use an explicit exact representation conversion",
                VerificationFailureReason.DefectFreedomUnproven);

        if (writtenBase is not null
            && !string.Equals(slotBase, writtenBase, StringComparison.Ordinal)
            && (slotIsTimeline || SmtTypeMapping.IsTimelineName(writtenBase)))
        {
            throw new EncoderRefusalException(
                $"{what} is a `{writtenBase}`, and {slotDescription} is a "
                + $"`{slotBase}`. One of the two is on the timeline, so the names "
                + "must be equal",
                VerificationFailureReason.RefusedOperator);
        }

        if (slotIsTimeline && writtenBase is null)
        {
            throw new EncoderRefusalException(
                $"{what} carries no type the encoder can read, and {slotDescription} "
                + $"is a `{slotBase}`. A `{slotBase}` slot takes a value "
                + $"the encoder can read as a `{slotBase}`",
                VerificationFailureReason.RefusedOperator);
        }

    }

    private BoolExpr BuildComparison(Expr lhs, Expr rhs, string op, bool everyField = false)
    {
        var rowType = BaseTypeNameOf(Function.ReturnType);
        SmtExprEncoder.SharedBaseType(op, rowType, _exprEncoder.BaseTypeOf(rhs));
        if (op == "==") return _exprEncoder.Equate(lhs, rhs, rowType, everyField);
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

    private Expr EncodeFunctionBody(BoundFunctionDecl fn, Environment env, bool needsValue = true)
    {
        if (fn.Body is null)
        {
            throw new EncoderUnknownException(
                $"call to `{fn.Name}` is not encoded by the SMT expression encoder: it has no "
                + "body to inline");
        }
        var framed = _rejectionArms is not null;
        var channels = framed || (_function is not null && Rejecting(fn)) ? ChannelsOf(fn) : null;
        if (framed)
            _channelFrames.Add((channels!, ScopeOf(fn)));
        _bodyDepth++;
        try
        {
            var value = EncodeBlock(fn.Body, env, BaseTypeNameOf(fn.ReturnType));
            if (value is null && needsValue)
                throw new EncoderUnknownException(
                    $"`{fn.Name}` rejects on every path, so the tier has no value to compare");
            if (channels is { IsEmpty: false })
                RefuseUnmodelledLandings(fn, channels);
            return value ?? _ctx.MkFalse();
        }
        finally
        {
            _bodyDepth--;
            if (framed)
                _channelFrames.RemoveAt(_channelFrames.Count - 1);
        }
    }

    private void RefuseUnmodelledLandings(BoundFunctionDecl fn, ChannelSet channels)
    {
        if (fn.Synthesized) return;
        foreach (var landing in fn.Checks.SelectMany(check => LandingSites.In(check.Condition.Syntax, _analysis))
            .Concat(LandingSites.In(fn.Body?.Syntax, _analysis)))
            if ((_rejectionArms is null || !_modelledLandings.Contains(landing.Node))
                && RejectionChannels.AcceptedAt(channels, landing.Type, landing.Declaring, _analysis).Count > 0)
                throw new EncoderRefusalException(
                    $"a landing at `{landing.Type.Name}` that rejects is in a position the SMT tier does not encode",
                    VerificationFailureReason.RefusedOperator);
    }

    private Expr? EncodeBlock(BoundBlock block, Environment env, string? resultBaseType = null)
    {
        return EncodeBlock(block, env.Fork(), resultBaseType, startIndex: 0);
    }

    private string? KindIdentity(BoundExpr written)
    {
        if (written.Synthesized || _channelFrames.Count == 0 || RejectionForms.Resolve(written) is not { } form)
            return null;
        var (channels, scope) = _channelFrames[^1];
        return KindIn(channels, form, scope)?.Identity;
    }

    private BodyRejection BodyRejectionOf(BoundExpr error, Environment env)
    {
        var when = _exprEncoder.CurrentPathGuard() ?? _ctx.MkTrue();
        if (error.Synthesized || RejectionForms.Resolve(error) is not { } form)
            return new(when, Kind: null, [], env);
        var (channels, scope) = _channelFrames[^1];
        return KindIn(channels, form, scope) is { } kind && RejectionForms.PayloadOf(form, kind) is { } payload
            ? new(when, kind, [.. payload.Select(value => HirWalk.DescendantsAndSelf(error).OfType<BoundExpr>()
                .First(node => !node.Synthesized && ReferenceEquals(node.Syntax, value.Node)))], env.Fork())
            : new(when, Kind: null, [], env);
    }

    private static RejectionKind? KindIn(ChannelSet channels, RejectionForm form, RejectionScope scope) =>
        RejectionHeads.Judge(form, channels, scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
            ? kind
            : null;

    private RejectionScope ScopeOf(BoundFunctionDecl bound)
    {
        if (bound.Synthesized)
            return _analysis.RejectionScope;
        if (_scopes.TryGetValue(bound, out var cached))
            return cached;
        var declaring = _analysis.VisibleModules.FirstOrDefault(module =>
            module.SyntaxTree is { } tree && ReferenceEquals(tree, bound.Syntax.Tree)) ?? _analysis.Module;
        var scope = ReferenceEquals(declaring, _analysis.Module)
            ? _analysis.RejectionScope
            : RejectionScope.For(declaring, _analysis.VisibleModules.ToList());
        _scopes[bound] = scope;
        return scope;
    }

    private void RecordLandingRejections(BoundExpr value, Expr encoded)
    {
        // A construct the engine made lands nowhere an author wrote.
        if (value.Synthesized)
            return;
        if (_inRowPattern && LandingSites.RecordLandingAt(value.Syntax, _analysis) is { } built)
            throw new EncoderRefusalException(
                $"the `is {{ … }}` row builds `{built.Declaring.Name}.{built.Record.Name}`, a record with checks, "
                + $"at line {value.Location.Line}, column {value.Location.Column}: the SMT tier does not model a "
                + "check that rejects the row there",
                VerificationFailureReason.RefusedOperator);
        if (_rejectionArms is null || _channelFrames.Count == 0)
            return;
        var channels = _channelFrames[^1].Channels;
        var guard = _exprEncoder.CurrentPathGuard();
        foreach (var (type, declaring) in LandingSites.TypesAt(value.Syntax, _analysis))
        {
            var accepted = RejectionChannels.AcceptedAt(channels, type, declaring, _analysis);
            if (accepted.Count == 0)
                continue;
            _modelledLandings.Add(value.Syntax);
            var checkEnv = new Environment();
            if (type.IsRecord)
            {
                foreach (var field in type.Fields)
                    if (field.Name is { } fieldName)
                        checkEnv.Bind(fieldName, _exprEncoder.Project(encoded, fieldName));
            }
            else
                checkEnv.Bind("value", encoded);
            BoolExpr passed = _ctx.MkTrue();
            var scope = RejectionScope.For(declaring, _analysis.VisibleModules.ToList());
            var declaringHir = _hir.Declaring(declaring);
            ImmutableArray<BoundCheck> boundChecks = type.IsRecord
                ? declaringHir.Declaration<BoundRecordDecl>(type.Name)?.Checks ?? []
                : declaringHir.Declaration<BoundTypeAliasDecl>(type.Name)?.Checks ?? [];
            foreach (var check in boundChecks)
            {
                _exprEncoder.PushPathGuard(passed);
                BoolExpr holds;
                try
                {
                    holds = Encode(check.Condition, checkEnv) as BoolExpr
                        ?? throw new EncoderUnknownException("a check at a landing did not encode as Boolean");
                    if (check.RejectionForm is not null && check.InlineVariant is null)
                        ReadCheckPayload(check, checkEnv, holds, [.. _rowPassedChecks ?? [], .. _calleeCheckAssumptions]);
                }
                finally { _exprEncoder.PopPathGuard(); }
                var kind = AliasRejectionKinds.KindOf(check, declaring.Name, type, scope);
                var carried = kind is null ? null : accepted.FirstOrDefault(k => k.SameAs(kind));
                if (carried is not null)
                {
                    var fails = _ctx.MkAnd(passed, _ctx.MkNot(holds));
                    _rejectionArms.Add((guard is null ? fails : _ctx.MkAnd(guard, fails), carried.Identity));
                    _bodyRejections?.Add(new(fails, Kind: null, [], checkEnv));
                    _rejectionArmLines?.Add((_inlinedCallees.Count == 0 ? null : _inlinedCallees[^1], value.Location.Line));
                }
                passed = _ctx.MkAnd(passed, holds);
            }
        }
    }

    private Expr? EncodeBlock(
        BoundBlock block,
        Environment localEnv,
        string? resultBaseType,
        int startIndex)
    {
        for (var index = startIndex; index < block.Statements.Length; index++)
        {
            var stmt = block.Statements[index];
            switch (stmt)
            {
                case BoundLet let:
                    var bound = Encode(
                        let.Value,
                        localEnv,
                        let.Annotation is { } annotated
                            ? BaseTypeNameOf(annotated)
                            : null);
                    localEnv.Bind(let.Name, bound);
                    break;
                case BoundReturn ret:
                {
                    return Encode(ret.Value, localEnv, resultBaseType);
                }
                case BoundReject reject when _rejectionArms is not null && _channelFrames.Count > 0:
                    // The path leaves as the rejection. Its payload runs first, so the payload's obligations hold on
                    // the path; its value is never read.
                    EncodePayload(reject.Error, localEnv);
                    _rejectionArms.Add((_exprEncoder.CurrentPathGuard() ?? _ctx.MkTrue(), KindIdentity(reject.Error)));
                    _rejectionArmLines?.Add((_inlinedCallees.Count == 0 ? null : _inlinedCallees[^1], reject.Location.Line));
                    _bodyRejections?.Add(BodyRejectionOf(reject.Error, localEnv));
                    return null;
                case BoundIf ifs:
                    var cond = _exprEncoder.EncodeCondition(ifs.Condition, localEnv.Table);
                    if (cond is not BoolExpr bcond)
                    {
                        throw new EncoderUnknownException("if condition is not Boolean");
                    }
                    var conditionLine = new[] { ifs.Condition.Location.Line };
                    _exprEncoder.PushPathGuard(bcond, conditionLine);
                    Expr? thenE;
                    try
                    {
                        _exprEncoder.OutcomeEntered?.Invoke(
                            OutcomeKey.At(ifs.Location, BranchSiteKind.If, 1), null, []);
                        thenE = EncodeBlock(ifs.Then, localEnv, resultBaseType);
                    }
                    finally { _exprEncoder.PopPathGuard(); }

                    _exprEncoder.PushPathGuard((BoolExpr)_ctx.MkNot(bcond), conditionLine);
                    Expr? elseE;
                    try
                    {
                        _exprEncoder.OutcomeEntered?.Invoke(
                            OutcomeKey.At(ifs.Location, BranchSiteKind.If, 0), null, []);
                        elseE = ifs.Else is { } elseBlock
                            ? EncodeBlock(elseBlock, localEnv, resultBaseType)
                            : EncodeBlock(block, localEnv.Fork(), resultBaseType, index + 1);
                    }
                    finally { _exprEncoder.PopPathGuard(); }

                    if (thenE is null || elseE is null)
                        return thenE ?? elseE;
                    return _exprEncoder.Ite(bcond, thenE, elseE);
                // A statement `match` that ends the block leaves through its arms.
                case BoundExpressionStatement { Expression: var statement }
                    when index == block.Statements.Length - 1 && HirBinder.Unwrap(statement) is BoundMatch match:
                    return _exprEncoder.EncodeStatementMatch(match, localEnv.Table);
                default:
                    throw new EncoderUnknownException($"statement `{AstShape.Excerpt(stmt)}` is not encoded");
            }
        }

        if (block.Result is null)
        {
            throw new EncoderUnknownException("block ends without a return");
        }
        return Encode(block.Result, localEnv, resultBaseType);
    }

    /// <summary>Reads the value a <c>reject</c> leaves with, so the obligations of its operations hold on the path. A
    /// part that cannot fail, such as a literal, a name or a case construction, reads only its parts; any other part
    /// reads whole. A part this tier cannot read keeps its path, which <see cref="ReachedUnreadPayload"/> checks.</summary>
    private void EncodePayload(BoundExpr error, Environment env) =>
        ReadPayloadOrKeepPath(error, env, $"the `reject` at line {error.Location.Line}");

    /// <summary>Reads the value <paramref name="check"/> rejects with, on the path where the checks in
    /// <paramref name="passed"/> hold and <paramref name="holds"/> does not. Its obligations carry that path. A part
    /// this tier cannot read is reached outside the rows' assumptions, which state that the check holds.</summary>
    private void ReadCheckPayload(BoundCheck check, Environment env, BoolExpr holds, IReadOnlyList<BoolExpr> passed)
    {
        var mark = _unreadPayloads.Count;
        _exprEncoder.PushPathGuard((BoolExpr)_ctx.MkNot(holds));
        try { ReadPayloadOrKeepPath(check.Rejects, env, $"the `check` at line {check.Location.Line}"); }
        finally { _exprEncoder.PopPathGuard(); }
        for (var i = mark; i < _unreadPayloads.Count; i++)
            _unreadPayloads[i] = (Conjoin([.. passed, _unreadPayloads[i].Reached]), _unreadPayloads[i].Reason, true);
    }

    private void ReadPayloadOrKeepPath(BoundExpr part, Environment env, string site)
    {
        try
        {
            ReadPayloadPart(part, env, site);
        }
        catch (EncoderUnknownException unknown) when (unknown is not EncoderResourceException)
        {
            _unreadPayloads.Add((
                _exprEncoder.CurrentPathGuard() ?? _ctx.MkTrue(),
                $"{site} rejects with a value this tier does not encode "
                + $"({unknown.Message}), and Z3 cannot rule out that an input of the claim reaches it",
                false));
        }
    }

    /// <summary>A claim is proved only when no input of it reaches a payload the tier could not read, because that
    /// payload may fail where the claim expects a rejection. Such a claim refuses, so the sampler answers.</summary>
    private DischargeResult? ReachedUnreadPayload(
        IReadOnlyList<BoolExpr> assumptions, IReadOnlyList<RowEncoding> rows, Expr[] evaluations)
    {
        foreach (var (reached, reason, outsideRows) in _unreadPayloads)
        {
            using var solver = SolverBounds.NewSolver(_ctx);
            foreach (var assumption in assumptions.Concat(_inputWidthBounds)) solver.Assert(assumption);
            if (rows.Count > 0 && !outsideRows)
                solver.Assert(_ctx.MkOr(rows.Select(row => Conjoin(row.Assumptions.ToList())).ToArray()));
            solver.Assert(reached);
            if (solver.Check(evaluations) != Status.UNSATISFIABLE)
                return new DischargeResult(DischargeStatus.Refused, reason, VerificationFailureReason.RefusedOperator);
        }
        return null;
    }

    private void ReadPayloadPart(BoundExpr part, Environment env, string site)
    {
        switch (HirBinder.Unwrap(part))
        {
            case BoundLiteral or BoundReference or BoundPath or BoundNone:
                break;
            case BoundMemberAccess { Symbol: BoundFieldSymbol } access:
                ReadPayloadPart(access.Object, env, site);
                break;
            case BoundCall { Target: not (BoundDeclarationSymbol or BoundIntrinsicSymbol) } construction:
                ReadPayloadParts([.. construction.Arguments], env, site);
                break;
            case BoundRecord record:
                ReadPayloadParts([.. record.Fields.Select(field => field.Value)], env, site);
                break;
            case BoundSet set:
                ReadPayloadParts([.. set.Elements], env, site);
                break;
            case BoundList list:
                ReadPayloadParts([.. list.Elements], env, site);
                break;
            case BoundSome some:
                ReadPayloadPart(some.Value, env, site);
                break;
            case BoundBinary { Operator: "+", Type.Identity: BoundTypeIdentity.BuiltIn { Name: "String" } } concatenation:
                ReadPayloadParts([concatenation.Left, concatenation.Right], env, site);
                break;
            case BoundConditional conditional:
                if (_exprEncoder.EncodeCondition(conditional.Condition, env.Table) is not BoolExpr condition)
                    throw new EncoderUnknownException("the condition of a `?:` is not Boolean");
                _exprEncoder.PushPathGuard(condition);
                try { ReadPayloadOrKeepPath(conditional.Then, env, site); }
                finally { _exprEncoder.PopPathGuard(); }
                _exprEncoder.PushPathGuard((BoolExpr)_ctx.MkNot(condition));
                try { ReadPayloadOrKeepPath(conditional.Else, env, site); }
                finally { _exprEncoder.PopPathGuard(); }
                break;
            default:
                Encode(part, env);
                break;
        }
    }

    /// <summary>Reads the parts of one value in the order the source writes them, the order in which they run
    /// (ADR-0072), so a part assumes the checks of each call to its left.</summary>
    private void ReadPayloadParts(IReadOnlyList<BoundExpr> parts, Environment env, string site)
    {
        foreach (var part in parts)
            ReadPayloadPart(part, env, site);
    }

    private Expr Encode(BoundExpr node, Environment env, string? expectedBaseType = null)
    {
        return _exprEncoder.Encode(node, env.Table, expectedBaseType);
    }

    private Expr EncodeProofOnlyNode(BoundExpr node, IReadOnlyDictionary<string, Expr> envTable)
    {
        var env = Environment.Wrap(envTable);
        return node switch
        {
            BoundCall call => EncodeCall(call, env),
            BoundIt subject when SubjectApplied(subject) is { } applied => EncodeFunctionCall(subject, applied, [], env),
            BoundBlock { Form: BoundBlockForm.Statement, Statements: [BoundReturn ret] } => Encode(ret.Value, env),
            BoundBlock { Form: BoundBlockForm.Block } block => EncodeBlock(block, env)
                ?? throw new EncoderUnknownException("the expression block rejects on every path"),
            _ => throw new EncoderUnknownException(
                $"expression `{AstShape.Excerpt(node)}` is not encoded"),
        };
    }

    private Expr EncodeMemberIntrinsic(
        BoundExpr receiver, string memberName, IReadOnlyList<BoundExpr> arguments, Environment env)
    {
        if (BuiltInBaseOf(receiver) == "Set")
            throw new EncoderRefusalException($"`{memberName}` is refused: {SmtExprEncoder.SetHasNoStructure}", VerificationFailureReason.RefusedOperator);

        switch (memberName)
        {
            case "sort" when arguments.Count == 2:
                throw new EncoderRefusalException(
                    "`sort` with linguistic collation is refused: the host supplies the collation table, and the proof tier has no pinned table to encode",
                    VerificationFailureReason.RefusedOperator);

            case "take" when arguments.Count == 1:
                return _ctx.MkExtract(
                    AsSequence(receiver, env, "take"),
                    _ctx.MkInt(0),
                    AsInteger(arguments[0], env, "take"));

            case "drop" when arguments.Count == 1:
            {
                var seq = AsSequence(receiver, env, "drop");
                var count = AsInteger(arguments[0], env, "drop");
                var remaining = (IntExpr)_ctx.MkSub(_ctx.MkLength(seq), count);
                var rest = _ctx.MkExtract(seq, count, remaining);
                return _ctx.MkITE(_ctx.MkLe(count, _ctx.MkInt(0)), seq, rest);
            }

            case "daysUntil" when arguments.Count == 1:
                return _ctx.MkSub(
                    AsInteger(arguments[0], env, "daysUntil"),
                    AsInteger(receiver, env, "daysUntil"));

            case string refusing when SmtExprEncoder.RefusalReasonFor(refusing) is { } reason:
                throw new EncoderRefusalException($"`{refusing}` is refused: {reason}", VerificationFailureReason.RefusedOperator);

            default:
                throw new EncoderUnknownException(
                    $"member call `{memberName}` is not encoded");
        }
    }

    private SeqExpr AsSequence(BoundExpr receiver, Environment env, string member) =>
        Encode(receiver, env) is { Sort: SeqSort } encoded
            ? (SeqExpr)encoded
            : throw new EncoderRefusalException(
            $"`{member}` is refused: its receiver does not encode as a sequence, so the "
            + "sequence theory this member is discharged under does not apply",
            VerificationFailureReason.RefusedOperator);

    private IntExpr AsInteger(BoundExpr argument, Environment env, string member) =>
        Encode(argument, env) as IntExpr
        ?? throw new EncoderRefusalException(
            $"`{member}` is refused: its count does not encode as an integer",
            VerificationFailureReason.RefusedOperator);

    private Expr EncodeCall(BoundCall call, Environment env)
    {
        if (BoundModule.ReceiverFunctionCall(call) is var (function, receiverArguments))
            return EncodeFunctionCall(call, function.Name, receiverArguments, env);

        var target = HirBinder.Unwrap(call.Callee);
        if (target.WrittenMemberAccess is var (receiver, member))
            return EncodeMemberIntrinsic(receiver, member, call.Arguments, env);

        var name = target.WrittenName
            ?? target.WrittenPath?[^1]
            ?? (target is BoundIt subject && SubjectApplied(subject) is { } applied
                ? applied
                : throw new EncoderUnknownException("call target is not a name"));
        return EncodeFunctionCall(call, name, call.Arguments, env);
    }

    /// <summary>The name of the function the subject <c>it</c> of a row applies, or null when it applies none.</summary>
    private string? SubjectApplied(BoundIt subject) =>
        _hir.SymbolAt(subject) is BoundDeclarationSymbol { Name: var name } ? name
            : _hir.SubjectReadByName(subject);

    /// <summary>A call of the function named <paramref name="name"/> with <paramref name="arguments"/> in its
    /// parameter order, its body inlined over them. <paramref name="call"/> is the call, or the bare <c>it</c> that
    /// applies a function taking no arguments.</summary>
    private Expr EncodeFunctionCall(BoundExpr call, string name, IReadOnlyList<BoundExpr> arguments, Environment env)
    {

        var foreign = _hir.ForeignCheckOwner(call);
        if (arguments.Count == 1 && call is BoundCall { Callee: var aliasTarget } && _analysis.AliasCall(aliasTarget.Syntax) is { } aliasPlan
            && (foreign is null || _analysis.NamesAliasIn(aliasTarget.Syntax, aliasPlan.AliasType, foreign)))
            return Encode(arguments[0], env, _analysis.BaseTypeName(aliasPlan.AliasType));

        if ((_functionsByName.ContainsKey(name) || _extraFunctions.ContainsKey(name)) && foreign is not null)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` is not encoded by the SMT expression encoder: a check of another module "
                + $"makes it, and this module's `{name}` is not that function");
        }

        if (!TryGetCallee(name, out var callee))
        {
            throw new EncoderUnknownException(
                $"call to `{name}` is not encoded by the SMT expression encoder: no function of "
                + "this module answers that name");
        }

        if (call is BoundCall { Callee: BoundIt } && arguments.Any(argument => argument is BoundFieldInit))
            throw CapabilityRefusal();

        if (callee.Parameters.Length != arguments.Count)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` has {arguments.Count} arg(s); expected {callee.Parameters.Length}");
        }

        var callEnv = new Environment();
        for (var position = 0; position < callee.Parameters.Length; position++)
        {
            var i = call is BoundCall applied ? applied.SlotAt(position) : position;
            var argSlot = BaseTypeNameOf(callee.Parameters[i].Type);
            var argExpr = Encode(arguments[i], env, argSlot);
            RefuseSlotMismatch(argExpr, callee.Parameters[i], $"argument {i + 1} to `{callee.Name}`", arguments[i]);
            BindIntoSlot(argExpr, ScopeTypeOf(callee.Parameters[i].Type), callee.Parameters[i].Name);
            callEnv.Bind(callee.Parameters[i].Name, argExpr);
        }

        if (_function is null)
        {
            var moduleVcFacts = new List<BoolExpr>();
            AssumeChecks(
                callee.Checks, callEnv, moduleVcFacts,
                guard: _exprEncoder.CurrentPathGuard());
            foreach (var fact in moduleVcFacts) _exprEncoder.RecordCalleeFact(fact);
        }
        else
        {
            AssumeChecks(
                callee.Checks, callEnv, _calleeCheckAssumptions, _calleeCheckFloors,
                _exprEncoder.CurrentPathGuard(), _calleeCheckEvidence, _calleeCheckSources, callee);
        }

        if (!_inlining.Add(callee.Name))
        {
            throw new EncoderUnknownException(
                $"call to `{callee.Name}` is recursive, and this tier inlines a callee rather "
                + "than reasoning about a fixed point, so it is not encoded");
        }
        Expr returned;
        _inlinedCallees.Add(callee.Name);
        try
        {
            returned = EncodeFunctionBody(callee, callEnv);
        }
        finally
        {
            _inlinedCallees.RemoveAt(_inlinedCallees.Count - 1);
            _inlining.Remove(callee.Name);
        }

        RefuseSlotMismatch(
            returned, callee.ReturnType, $"the return of `{callee.Name}`",
            $"the value `{callee.Name}` returns");
        return returned;
    }

    private bool TryGetCallee(string name, out BoundFunctionDecl callee)
    {
        if (_extraFunctions.TryGetValue(name, out callee!))
            return true;
        if (_functionsByName.TryGetValue(name, out callee!))
            return true;
        callee = null!;
        return false;
    }

    /// <summary>The rejection channels <paramref name="function"/> declares.</summary>
    private ChannelSet ChannelsOf(BoundFunctionDecl function) =>
        function.Synthesized ? ChannelSet.Empty : function.ChannelsIn(_analysis.RejectionDomains);

    /// <summary>Whether <paramref name="function"/> rejects, through a clause of its own or an extern's host.</summary>
    private static bool Rejecting(BoundFunctionDecl function) =>
        function.Synthesized ? function.Rejects.Length > 0 : function.EffectiveRejects is not null;

    private string BaseTypeNameOf(BoundTypeRef type) => type.BaseTypeName(_analysis);

    private BoundType? BindTypeOf(BoundTypeRef type) => type.Bind(_analysis);

    private static ScopeType ScopeTypeOf(BoundTypeRef type) =>
        type.AsScopeType
            ?? throw new EncoderUnknownException("synthesized type reference has no bound type");

    /// <summary>The value a row input holds, without the label of a named input.</summary>
    private static BoundExpr WrittenValue(BoundRowInput input) =>
        HirBinder.Unwrap(input.Value) is BoundFieldInit { IsMapEntry: false } named ? named.Value : input.Value;

    /// <summary>A read of the input <paramref name="name"/> the engine makes itself, standing at <paramref name="at"/>.</summary>
    private static BoundUnresolvedReference SynthesizedName(string name, SourceLocation at) =>
        new BoundUnresolvedReference(Synthesis.NoSyntax, null, name) { Synthesized = true, SynthesizedAt = at };

    /// <summary>A read of the field <paramref name="member"/> off <paramref name="receiver"/> the engine makes itself,
    /// standing where the receiver stands. A field off <c>self</c> reads as the field, as a written <c>self.F</c> does.</summary>
    private static BoundExpr SynthesizedField(BoundExpr receiver, string member) =>
        receiver is BoundUnresolvedReference { Synthesized: true, Name: "self" }
            ? new BoundFieldReference(Synthesis.NoSyntax, null, member, new BoundFieldSymbol(member), WrittenWithSelf: true)
            {
                SelfObject = receiver, Synthesized = true, SynthesizedAt = receiver.Location,
            }
            : new BoundMemberAccess(Synthesis.NoSyntax, null, receiver, member, null)
            {
                Synthesized = true, SynthesizedAt = receiver.Location,
            };

    private void SeedInputBaseType(Expr z3Const, ScopeType type)
    {
        if (type.Bind(_analysis) is { } bound && _analysis.InputReadRefusal(bound) is { } reason)
            throw new EncoderUnknownException(reason);
        _exprEncoder.SeedBaseType(z3Const, _analysis.BaseTypeName(type));
    }

    private Sort SortForType(ScopeType typeRef)
    {
        var baseName = _analysis.BaseTypeName(typeRef);
        return SmtTypeMapping.SortFor(_ctx, baseName);
    }

    private SmtExprEncoder.IntWidth BindIntoSlot(Expr written, ScopeType slotType, string slotName)
    {
        var baseName = _analysis.BaseTypeName(slotType);
        if (!SlotObligation.CanCarry(written, baseName))
        {
            throw new SlotObligationRefusalException(
                "defect-freedom could not be established — no whole-number width obligation can be " +
                $"recorded for the value written into the `{baseName}` slot `{slotName}`, so every " +
                "`+`/`-`/`*` reading that slot goes unchecked; write the input at the slot's declared " +
                "type; until then Z3 refuses and the claim is sampled, not proven (ADR-0009)");
        }
        var width = SmtExprEncoder.WidthForBaseType(baseName);
        _exprEncoder.SeedIntWidth(written, width);
        return width;
    }

    private const int MaxModelBindings = 8;

    private static List<(string Name, string Value)> ExtractBindings(RemoteModel model, Func<string, bool> minted)
    {
        var bindings = new List<(string Name, string Value)>();
        foreach (var binding in model.Bindings)
        {
            var name = binding.Name;
            if (IsEncoderInternal(name) || minted(name) || IsSolverDivisionByZero(binding)) continue;
            bindings.Add((name, Z3Values.Render(binding.Value)));
        }
        bindings.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return bindings;
    }

    private static bool IsEncoderInternal(string name) =>
        name.StartsWith(SmtExprEncoder.TimeLiteralPrefix, StringComparison.Ordinal);

    private static bool IsSolverDivisionByZero(SmtModelBinding binding) =>
        binding.IsFunction && binding.Name is "/0" or "div0" or "mod0" or "rem0";

    private static WitnessModel? BuildWitness(List<(string Name, string Value)> shown, int omitted)
    {
        if (shown.Count == 0) return null;
        var fields = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        foreach (var (name, value) in shown)
            fields[name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: value);
        if (omitted > 0)
        {
            fields["…"] = new WitnessModel(
                WitnessKind.Primitive,
                PrimitiveValue: $"{omitted} more binding{(omitted == 1 ? "" : "s")} omitted");
        }
        return new WitnessModel(WitnessKind.Shape, Fields: fields);
    }

    public void Dispose()
    {
        if (_ownsContext) _ctx.Dispose();
    }

    private sealed class Environment
    {
        private readonly Dictionary<string, Expr> _table;

        public Environment() => _table = new Dictionary<string, Expr>(StringComparer.Ordinal);
        private Environment(Dictionary<string, Expr> seed) => _table = seed;

        public static Environment Wrap(IReadOnlyDictionary<string, Expr> table)
        {
            var copy = new Dictionary<string, Expr>(StringComparer.Ordinal);
            foreach (var kv in table) copy[kv.Key] = kv.Value;
            return new Environment(copy);
        }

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

internal class EncoderRefusalException : EncoderUnknownException
{
    public EncoderRefusalException(string message, VerificationFailureReason reason)
        : base(message) => Reason = reason;

    public VerificationFailureReason Reason { get; }
}

internal sealed class EncoderOrderingRefusalException : EncoderRefusalException
{
    public EncoderOrderingRefusalException(string message)
        : base(message, VerificationFailureReason.RefusedOperator) { }
}

internal sealed class SlotObligationRefusalException : EncoderUnknownException
{
    public SlotObligationRefusalException(string message) : base(message) { }
}

internal sealed class EncoderResourceException(string message)
    : EncoderRefusalException(message, VerificationFailureReason.OperationalResourceFailure);
