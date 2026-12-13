using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Smt;

internal sealed partial class SmtEncoder : IDisposable
{
    private readonly Context _ctx;

    private readonly FunctionDecl? _function;

    private readonly bool _ownsContext;

    private readonly HashSet<string> _inlining = new(StringComparer.Ordinal);

    private readonly Dictionary<string, FunctionDecl> _functionsByName;
    private readonly ModuleAnalysis _analysis;
    private readonly BoundModule _hir;

    private List<(BoolExpr When, string? Kind)>? _rejectionArms;

    private bool _inRowPattern;

    private List<(string? Callee, int Line)>? _rejectionArmLines;

    private readonly List<string> _inlinedCallees = new();

    private readonly List<(ChannelSet Channels, RejectionScope Scope)> _channelFrames = new();

    // The rejection scope of each function's declaring module.
    private readonly Dictionary<FunctionDecl, RejectionScope> _scopes = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<object> _modelledLandings = new(ReferenceEqualityComparer.Instance);
    private readonly SmtExprEncoder _exprEncoder;

    private readonly List<BoolExpr> _calleeCheckAssumptions = new();
    private readonly List<UnsatCoreAssumption> _calleeCheckEvidence = new();

    private readonly List<int> _calleeCheckFloors = new();

    private readonly List<(CheckClause Clause, Environment Frame)> _calleeCheckSources = new();

    private readonly List<string> _calleeCheckOwners = new();

    private readonly List<BoolExpr> _inputWidthBounds = new();

    private readonly List<BoolExpr> _representableInputBounds = new();

    private int _bodyDepth;

    public SmtEncoder(FunctionDecl function, ModuleDecl module)
        : this(function, module, EngineModules.Bind(module)) { }

    internal bool ResolveRecordWitnesses { get; init; }

    internal bool CompareCalleeRejections { get; init; }

    internal Action<IReadOnlyList<BoolExpr>>? AntecedentSink { get; init; }

    internal SmtEncoder(FunctionDecl function, ModuleDecl module, BoundModule hir)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(hir);

        _function = function;
        _ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        _ownsContext = true;
        var analysis = hir.Analysis;
        _functionsByName = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);
        _analysis = analysis;
        _hir = hir;

        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            analysis.MemberAliasChecks, new MatchVariantModel(analysis))
        {
            TableBase = TableBaseOf(hir),
            TableWidens = TableWidensOf(hir),
            ReadsAliasValue = AliasValueReadsOf(hir),
            ReadsOptionPayload = hir.ReadsPresentValue,
            ReadsVariant = VariantReadsOf(hir),
            TableCase = TableCaseOf(hir),
            BareUnion = PayloadCaseConstruction.TableUnionOf(hir),
            CallsFunction = PayloadCaseConstruction.CallsOf(analysis),
            MemberReadRefusal = analysis.MemberReadRefusal,
            MemberRecordOf = analysis.MemberRecordOf,
            Hir = hir,
        };
        _exprEncoder.Encoded = RecordLandingRejections;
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
        Func<string, string, IReadOnlyList<CheckClause>>? memberChecks = null,
        bool withMemberChecks = true,
        ModuleDecl? roundingIn = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(hir);
        return new SmtEncoder(
            ctx,
            hir,
            memberType ?? hir.Analysis.MemberBaseTypeName,
            withMemberChecks ? memberChecks ?? hir.Analysis.MemberAliasChecks : null,
            roundingIn)._exprEncoder;
    }

    private SmtEncoder(
        Context ctx,
        BoundModule hir,
        Func<string, string, string?> memberType,
        Func<string, string, IReadOnlyList<CheckClause>>? memberChecks,
        ModuleDecl? roundingIn)
    {
        _function = null;
        _ctx = ctx;
        _ownsContext = false;
        var analysis = hir.Analysis;
        _functionsByName = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);
        _analysis = analysis;
        _hir = hir;
        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, memberType, new DeclaredEqualityModel(analysis),
            memberChecks, new MatchVariantModel(analysis))
        {
            TableBase = TableBaseOf(hir),
            TableWidens = TableWidensOf(hir),
            ReadsAliasValue = AliasValueReadsOf(hir),
            ReadsOptionPayload = hir.ReadsPresentValue,
            ReadsVariant = VariantReadsOf(hir),
            TableCase = TableCaseOf(hir),
            BareUnion = PayloadCaseConstruction.TableUnionOf(hir),
            CallsFunction = PayloadCaseConstruction.CallsOf(analysis),
            MemberReadRefusal = analysis.MemberReadRefusal,
            MemberRecordOf = analysis.MemberRecordOf,
            Hir = hir,
        };
        _exprEncoder.Encoded = RecordLandingRejections;
    }

    private static Func<QualifiedIdentifierExpr, bool> VariantReadsOf(BoundModule hir) =>
        path => hir.SymbolOf(path) is BoundVariantSymbol;

    internal static Func<AstNode, int, bool> AliasValueReadsOf(BoundModule hir) => (node, parts) =>
    {
        var receiver = node switch
        {
            MemberAccessExpr { MemberName: "Value" } member => hir.TypeOf(member.Object),
            QualifiedIdentifierExpr path when path.Parts[parts] == "Value" && parts == path.Parts.Count - 1 =>
                hir.SymbolOf(path) is BoundMemberSymbol { Owner: var owner } ? owner : null,
            QualifiedIdentifierExpr path when path.Parts[parts] == "Value" && parts >= 1 =>
                hir.PathPrefixTypeOf(path, parts),
            _ => null,
        };
        return receiver is not null
            && hir.Analysis.ResolveBaseType(receiver) is { AliasHops: >= 1 }
            && !hir.Analysis.DeclaresMember(receiver, "Value");
    };

    /// <summary>The built-in base type of the value <paramref name="hir"/> types a node with, such as <c>Decimal</c>
    /// for a literal a table column reads as a decimal.</summary>
    private static Func<AstNode, string?> TableBaseOf(BoundModule hir) => node =>
        hir.TypeOf(node) is { } type
        && hir.Analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;

    internal static Func<AstNode, bool> TableWidensOf(BoundModule hir) => node =>
        hir.ConversionAt(node) is var conversion
        && (Widens(conversion)
            || conversion is BoundConversionKind.Path(var first, var then) && (Widens(first) || Widens(then)));

    internal static Func<AstNode, (string Union, string Case)?> TableCaseOf(BoundModule hir) => node =>
        hir.ConversionAt(node) switch
        {
            BoundConversionKind.ToCase toCase => (hir.Analysis.BaseTypeName(toCase.Union), toCase.Case),
            BoundConversionKind.Path(_, BoundConversionKind.ToCase toCase) => (hir.Analysis.BaseTypeName(toCase.Union), toCase.Case),
            _ => null,
        };

    private static bool Widens(BoundConversionKind? conversion) =>
        conversion is BoundConversionKind.Widen { From: "Integer", To: "Decimal" };

    private FunctionDecl Function => _function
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
        DefectCounterexample? Defect = null);

    public readonly record struct DefectCounterexample(DefectKind Kind, string Detail, WitnessModel? Witness);

    public enum DischargeStatus
    {
        Verified,
        Failed,
        Unverified,

        Refused,
    }

    public DischargeResult Discharge(
        ForallBlock proof,
        bool collectProofEvidence = false,
        Action<string>? captureVerifiedQuery = null)
    {
        ArgumentNullException.ThrowIfNull(proof);

        try
        {
            return DischargeInternal(proof, collectProofEvidence, captureVerifiedQuery);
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

    internal DischargeResult FindDomainInput(ForallBlock proof)
    {
        _findDomainInput = true;
        try { return Discharge(proof); }
        finally { _findDomainInput = false; }
    }

    private bool _findDomainInput;

    private DischargeResult DomainInput(
        IReadOnlyList<BoolExpr> assumptions, IReadOnlyList<RowEncoding> rows, IReadOnlyList<BoolExpr> goals,
        Expr[] evaluations, ForallBlock proof, IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields,
        IReadOnlyList<UnionInput> unionInputs, IReadOnlyList<RecordInput> recordInputs)
    {
        using var solver = SolverBounds.NewSolver(_ctx, 0);
        foreach (var assumption in assumptions) solver.Assert(assumption);
        foreach (var bound in _inputWidthBounds) solver.Assert(bound);
        if (rows.Count > 0)
            solver.Assert(_ctx.MkOr(rows.Select(RowDomain).ToArray()));
        var answer = solver.Check(evaluations);
        return answer switch
        {
            Status.SATISFIABLE => BuildFailure(
                solver.Model, goals, proof, recordFields, unionInputs, recordInputs, _exprEncoder.IsMintedSymbol),
            Status.UNSATISFIABLE => new DischargeResult(DischargeStatus.Verified, null),
            _ => new DischargeResult(
                DischargeStatus.Unverified,
                $"solver returned unknown{SolverUnknown.Describe(solver.ReasonUnknown)}",
                SolverUnknown.Classify(solver.ReasonUnknown)),
        };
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
        ForallBlock proof,
        bool collectProofEvidence,
        Action<string>? captureVerifiedQuery)
    {
        _calleeCheckAssumptions.Clear();
        _calleeCheckEvidence.Clear();
        _calleeCheckFloors.Clear();
        _calleeCheckSources.Clear();
        _calleeCheckOwners.Clear();
        _inputWidthBounds.Clear();
        _representableInputBounds.Clear();
        _exprEncoder.DropObligationsSince(0);
        var fieldReadMark = _exprEncoder.InputFieldReadCount;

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

        var antecedentMark = _exprEncoder.OverflowObligations.Count;
        try
        {
            if (proof.Where is not null)
            {
                var encoded = Encode(proof.Where, env);
                if (encoded is not BoolExpr w)
                {
                    throw new EncoderUnknownException("`where` clause did not encode as Boolean");
                }
                assumptions.Add(w);
                trackedAssumptions.Add(new UnsatCoreAssumption(
                    w, new ProofAssumption("where clause", proof.Where.Location.Line, proof.Where.Location.Column)));
            }

            AssumeBindingAliasChecks(proof, env, assumptions, trackedAssumptions);

            AssumeAntecedentObligations(antecedentMark, assumptions);
        }
        finally
        {
            _exprEncoder.DropObligationsSince(antecedentMark);
        }

        var globalObEnd = _exprEncoder.OverflowObligations.Count;

        var rows = new List<RowEncoding>(proof.Assertions.Count);
        foreach (var assertion in proof.Assertions)
        {
            rows.Add(EncodeAssertion(assertion, env));
        }
        var goals = rows.Select(r => r.Goal).ToList();
        var recordFields = EncodeRecordFields(proof, env);
        var recordInputs = RecordInputs(proof, env, unionInputs, fieldReadMark);

        BoolExpr conjunction = goals.Count switch
        {
            0 => _ctx.MkTrue(),
            1 => goals[0],
            _ => _ctx.MkAnd(goals.ToArray()),
        };

        assumptions.AddRange(_calleeCheckAssumptions);
        trackedAssumptions.AddRange(_calleeCheckEvidence);

        assumptions.AddRange(_exprEncoder.DomainAxioms);
        if (CompareCalleeRejections)
            assumptions.AddRange(_inputWidthBounds);
        AntecedentSink?.Invoke(assumptions);
        var evaluations = goals.Cast<Expr>()
            .Concat(recordFields.Select(f => f.Value))
            .Concat(unionInputs.SelectMany(u => u.Recognisers.Select(r => r.Test)))
            .Concat(unionInputs.SelectMany(u => u.Recognisers.SelectMany(r => r.Readings.Select(reading => reading.Value))))
            .Concat(recordInputs.SelectMany(r => Leaves(r.Fields)))
            .ToArray();
        if (_findDomainInput)
            return DomainInput(assumptions, rows, goals, evaluations, proof, recordFields, unionInputs, recordInputs);

        BoolExpr fullGoal = assumptions.Count switch
        {
            0 => conjunction,
            1 => _ctx.MkImplies(assumptions[0], conjunction),
            _ => _ctx.MkImplies(_ctx.MkAnd(assumptions.ToArray()), conjunction),
        };

        DischargeResult Counterexample(RemoteModel model, string? lead) =>
            BuildFailure(model, goals, proof, recordFields, unionInputs, recordInputs, _exprEncoder.IsMintedSymbol, lead);

        using var solver = SolverBounds.NewSolver(_ctx, coreFallback: CompareCalleeRejections);
        solver.Assert(_ctx.MkNot(fullGoal));
        var status = solver.Check(evaluations);
        var primaryQuery = status == Status.UNSATISFIABLE && captureVerifiedQuery is not null
            ? solver.ToString()
            : null;

        return status switch
        {
            Status.UNSATISFIABLE => BuildVerifiedResult(
                assumptions, trackedAssumptions, rows, globalObEnd, collectProofEvidence,
                primaryQuery, captureVerifiedQuery, evaluations, Counterexample),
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
        int globalObEnd,
        bool collectProofEvidence,
        string? primaryQuery,
        Action<string>? captureVerifiedQuery,
        Expr[] evaluations,
        Func<RemoteModel, string?, DischargeResult> counterexample)
    {
        var defect = DischargeDefectFreedom(assumptions, rows, globalObEnd, evaluations, counterexample);
        if (defect is not null) return defect.Value;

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
            captureVerifiedQuery!(primaryQuery);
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
        int globalObEnd,
        Expr[] evaluations,
        Func<RemoteModel, string?, DischargeResult> counterexample)
    {
        if (_exprEncoder.OverflowObligations.Count == 0) return null;

        var baseAssumptions = new List<BoolExpr>(globalAssumptions);
        baseAssumptions.AddRange(_inputWidthBounds);

        var noGated = System.Array.Empty<GatedCheck>();
        var globalScope = CheckOverflowSlice(0, globalObEnd, baseAssumptions, noGated, evaluations, counterexample);
        if (globalScope is not null) return globalScope;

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

    private static DischargeResult BuildFailure(
        RemoteModel model, IReadOnlyList<BoolExpr> goals, ForallBlock proof,
        IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields,
        IReadOnlyList<UnionInput> unionInputs, IReadOnlyList<RecordInput> recordInputs, Func<string, bool> minted,
        string? lead = null)
    {
        var bindings = ExtractBindings(model, minted);
        var cases = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        foreach (var input in unionInputs)
        {
            var index = bindings.FindIndex(b => string.Equals(b.Name, input.Name, StringComparison.Ordinal));
            var chosen = input.Recognisers
                .FirstOrDefault(r => string.Equals(model.Eval(r.Test), "true", StringComparison.Ordinal));
            if (index < 0 || chosen.Variant is null) continue;
            var (text, witness) = ShowCase(model, chosen.Variant, chosen.Readings);
            bindings[index] = (input.Name, text);
            if (witness is not null) cases[input.Name] = witness;
        }
        foreach (var input in recordInputs)
        {
            var index = bindings.FindIndex(b => string.Equals(b.Name, input.Name, StringComparison.Ordinal));
            if (index < 0 || ShowRecord(model, input.Type, input.Fields) is not { } record) continue;
            bindings[index] = (input.Name, record.Text);
            cases[input.Name] = record.Witness;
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

    internal static (string Text, WitnessModel? Witness) ShowCase(
        RemoteModel model, string variant, IReadOnlyList<(string? Field, Expr Value)> readings)
    {
        var shown = new List<(string? Field, string Value)>();
        foreach (var (field, value) in readings)
        {
            if (Readable(model.Eval(value)) is { } text)
                shown.Add((field, text));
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
                    ["value"] = new(WitnessKind.Primitive, PrimitiveValue: held.Value),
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
                    s => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: s.Value),
                    StringComparer.Ordinal)));

    }

    private static (string Text, WitnessModel Witness)? ShowRecord(
        RemoteModel model, string type, IReadOnlyList<SmtExprEncoder.FieldRead> reads)
    {
        var parts = new List<string>();
        var fields = new Dictionary<string, WitnessModel>(StringComparer.Ordinal);
        foreach (var read in reads)
        {
            if (read is { Type: { } nestedType, Fields.Count: > 0 })
            {
                if (ShowRecord(model, nestedType, read.Fields) is { } nested)
                {
                    parts.Add($"{read.Name}: {nested.Text}");
                    fields[read.Name] = nested.Witness;
                }
                continue;
            }
            if (Readable(model.Eval(read.Value)) is { } value)
            {
                parts.Add($"{read.Name}: {value}");
                fields[read.Name] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: value);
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
        reads.SelectMany(r => r.Fields.Count > 0 ? Leaves(r.Fields) : [r.Value]);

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

    private sealed record UnionInput(
        string Name, IReadOnlyList<(string Variant, Expr Test, IReadOnlyList<(string? Field, Expr Value)> Readings)> Recognisers);

    private sealed record RecordInput(string Name, string Type, IReadOnlyList<SmtExprEncoder.FieldRead> Fields);

    private List<RecordInput> RecordInputs(ForallBlock proof, Environment env, IReadOnlyList<UnionInput> unionInputs, int since)
    {
        var inputs = new List<RecordInput>();
        var names = proof.Bindings.Select(b => b.Name)
            .Distinct(StringComparer.Ordinal)
            .Where(n => !unionInputs.Any(u => string.Equals(u.Name, n, StringComparison.Ordinal)));
        foreach (var name in names)
        {
            if (!env.TryGet(name, out var term)) continue;
            if (_exprEncoder.FieldsReadOff(term, since) is { Type: { } type, Fields.Count: > 0 } reads)
                inputs.Add(new RecordInput(name, type, reads.Fields));
        }
        return inputs;
    }

    private List<UnionInput> UnionInputs(ForallBlock proof, Environment env)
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
            var mark = _exprEncoder.OverflowObligations.Count;
            inputs.Add(new UnionInput(name, variants
                .Select(v => (v.Name, (Expr)_ctx.MkApp(_exprEncoder.RecogniserFor(term, union, v.Name), term),
                    _exprEncoder.CaseReadings(term, union, v)))
                .ToList()));
            _exprEncoder.DropObligationsSince(mark);
        }
        return inputs;
    }

    private List<(string Param, IReadOnlyList<string> Path, Expr Value)> EncodeRecordFields(
        ForallBlock proof, Environment env)
    {
        var fields = new List<(string Param, IReadOnlyList<string> Path, Expr Value)>();
        if (!ResolveRecordWitnesses) return fields;
        var mark = _exprEncoder.OverflowObligations.Count;
        foreach (var binding in proof.Bindings)
        {
            if (_hir.RangeOf(binding) is not { } type) continue;
            CollectRecordFields(
                binding.Name,
                new IdentifierExpr(binding.Name, binding.Location),
                type.Head,
                [],
                env,
                fields);
        }
        _exprEncoder.DropObligationsSince(mark);
        return fields;
    }

    private void CollectRecordFields(
        string param, AstNode receiver, string typeName, IReadOnlyList<string> path, Environment env,
        List<(string Param, IReadOnlyList<string> Path, Expr Value)> fields)
    {
        if (path.Count > 2 || _analysis.AggregateEqualityFor(typeName) is not { } record) return;
        foreach (var (name, type) in record.FieldSignature)
        {
            var access = new MemberAccessExpr(receiver, name, receiver.Location);
            IReadOnlyList<string> fieldPath = [.. path, name];
            if (_analysis.AggregateEqualityFor(type) is not null)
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

    private static WitnessModel? WithRecordFields(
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
                level[path[^1]] = Z3Values.Render(model.Eval(value));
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
                    : new WitnessModel(WitnessKind.Primitive, PrimitiveValue: (string)pair.Value),
                StringComparer.Ordinal));
    }

    private static (int Index, int Line) FindFailingRow(
        RemoteModel model, IReadOnlyList<BoolExpr> goals, ForallBlock proof)
    {
        for (int i = 0; i < goals.Count; i++)
        {
            if (string.Equals(model.Eval(goals[i]), "false", StringComparison.Ordinal))
                return (i, proof.Assertions[i].Location.Line);
        }
        return (-1, 0);
    }

    private void AssumeChecks(
        IReadOnlyList<CheckClause> checks, Environment env, List<BoolExpr> assumptions,
        List<int>? floors = null, BoolExpr? guard = null,
        List<UnsatCoreAssumption>? tracked = null,
        List<(CheckClause Clause, Environment Frame)>? sources = null,
        string? owner = null)
    {
        foreach (var check in checks)
        {
            var encoded = Encode(check.Condition, env);
            if (encoded is not BoolExpr b)
            {
                throw new EncoderUnknownException(
                    "`check` precondition did not encode as Boolean");
            }
            var assumption = guard is null ? b : (BoolExpr)_ctx.MkImplies(guard, b);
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
            if (sources is not null) _calleeCheckOwners.Add(owner ?? "");
        }
    }

    private void AssumeBindingAliasChecks(
        ForallBlock proof, Environment env, List<BoolExpr> assumptions,
        List<UnsatCoreAssumption> tracked)
    {
        void AssumeFor(string name, BoundType? type)
        {
            if (type is null) return;
            if (!env.TryGet(name, out var z3Const)) return;
            var aliasEnv = new Environment();
            aliasEnv.Bind("value", z3Const);
            AssumeChecks(_analysis.AliasChecksOf(type), aliasEnv, assumptions, tracked: tracked);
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
        ParamDecl parameter,
        Expr input,
        Environment callEnv,
        bool tolerateUnknownChecks)
    {
        var encoded = new List<RowSlotLandingCheck>();
        if (_analysis.BindType(parameter.Type) is not { } bound)
        {
            if (tolerateUnknownChecks)
                return encoded;
            throw new EncoderUnknownException($"the type of parameter `{parameter.Name}` does not bind");
        }
        var aliasEnv = new Environment();
        aliasEnv.Bind("value", input);
        var aliasChecks = _analysis.AliasDeclarationsOf(bound)
            .Reverse()
            .SelectMany(declaration => ((TypeAliasDecl)declaration.Declaration).Checks);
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
                new IdentifierExpr(parameter.Name, parameter.Location),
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
        ParamDecl parameter,
        Expr input,
        Environment callEnv,
        List<BoolExpr> assumptions,
        List<UnsatCoreAssumption> tracked,
        List<DefectRegion> regions)
    {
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
                    Array.Empty<GatedCheck>()));
        }
    }

    /// <summary>A row input and the parameter it fills.</summary>
    private sealed record ParameterInput(AstNode Input, string Name);

    private List<ParameterInput> ParameterInputsOf(VerifyAssertion assertion)
    {
        var paramCount = Function.Params.Count;
        var rowInputs = _hir.Row(assertion)?.InputsBySlot().ToList() ?? [];
        if (rowInputs.Any(input => input.Slot!.Kind == BoundRowSlotKind.Capability))
        {
            throw new EncoderRefusalException(
                "capability-bearing verify rows are not encoded",
                VerificationFailureReason.RefusedOperator);
        }
        var typedInputs = rowInputs
            .Where(input => input.Slot!.Kind == BoundRowSlotKind.Parameter)
            .Select(input => new ParameterInput(input.Written, input.Slot!.Name))
            .ToList();
        var parameterInputs = assertion.Inputs.Count == paramCount
            && (TransitionClaimFunctions.IsHidden(Function) || typedInputs.Count == 0)
                ? assertion.Inputs.Select((input, index) => new ParameterInput(input, Function.Params[index].Name)).ToList()
                : typedInputs;
        if (parameterInputs.Count != paramCount)
        {
            throw new EncoderUnknownException(
                $"assertion tuple has {parameterInputs.Count} parameter input(s) but function expects {paramCount}");
        }
        return parameterInputs;
    }

    private RowEncoding EncodeAssertion(VerifyAssertion assertion, Environment env)
    {
        var parameterInputs = ParameterInputsOf(assertion);

        var regions = new List<DefectRegion>();
        var empty = System.Array.Empty<BoolExpr>();
        var emptyGated = System.Array.Empty<GatedCheck>();

        var calleeMark = _calleeCheckAssumptions.Count;
        var landingPreconditions = new List<BoolExpr>();
        var trackedLandingPreconditions = new List<UnsatCoreAssumption>();

        var callEnv = new Environment();
        foreach (var parameterInput in parameterInputs)
        {
            var parameter = Function.Params.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, parameterInput.Name, StringComparison.Ordinal))
                ?? throw new EncoderUnknownException($"row input names no parameter `{parameterInput.Name}`");
            var inputStart = _exprEncoder.OverflowObligations.Count;
            var inputSlot = _analysis.BaseTypeName(parameter.Type);
            var inputExpr = Encode(parameterInput.Input, env, inputSlot);
            RefuseSlotMismatch(inputExpr, parameter, $"row input `{parameter.Name}`", parameterInput.Input);
            BindIntoSlot(inputExpr, parameter.Type, parameter.Name);
            callEnv.Bind(parameter.Name, inputExpr);
            regions.Add(new DefectRegion(
                inputStart,
                _exprEncoder.OverflowObligations.Count,
                empty,
                emptyGated));
            AssumeRowSlotLandingChecks(
                parameter,
                inputExpr,
                callEnv,
                landingPreconditions,
                trackedLandingPreconditions,
                regions);
        }
        var rowPreconditions = new List<BoolExpr>(landingPreconditions);
        var trackedRowPreconditions = new List<UnsatCoreAssumption>(trackedLandingPreconditions);
        foreach (var check in Function.Checks)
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
            trackedRowPreconditions.Add(new UnsatCoreAssumption(
                b,
                new ProofAssumption(
                    check.Label is null ? "check clause" : $"check '{check.Label}'",
                    check.Location.Line,
                    check.Location.Column)));
        }

        var passedRowChecks = new List<BoolExpr>(rowPreconditions);
        var bodyStart = _exprEncoder.OverflowObligations.Count;
        var rejecting = ExternContracts.GetEffectiveRejects(Function) is not null;
        _rejectionArms = rejecting ? new List<(BoolExpr, string?)>() : null;
        _modelledLandings.Clear();
        Expr lhsValue;
        List<(BoolExpr When, string? Kind)> arms;
        try
        {
            lhsValue = EncodeFunctionBody(Function, callEnv);
            arms = _rejectionArms ?? [];
        }
        finally
        {
            _rejectionArms = null;
        }
        var bodyCalleeEnd = _calleeCheckAssumptions.Count;
        var bodyGated = new List<GatedCheck>();
        for (int i = calleeMark; i < _calleeCheckAssumptions.Count; i++)
            bodyGated.Add(new GatedCheck(_calleeCheckFloors[i], _calleeCheckAssumptions[i]));
        regions.Add(new DefectRegion(
            bodyStart, _exprEncoder.OverflowObligations.Count, passedRowChecks, bodyGated));

        var expectation = assertion.Expected;
        if (expectation.RejectsValue is { } rejected)
            return EncodeRejectsRow(
                assertion,
                rejected,
                callEnv,
                arms,
                calleeMark,
                landingPreconditions,
                trackedLandingPreconditions,
                regions);
        if (arms.Count > 0 && CompareCalleeRejections)
            throw new EncoderUnknownException(
                "the function rejects through its body, which a comparison of two calls does not model");
        Expr? rhsValue = null;
        BoolExpr? patternComparison = null;
        if (expectation.PatternItems is { Count: > 0 } items && !CompareCalleeRejections)
        {
            var patternStart = _exprEncoder.OverflowObligations.Count;
            _inRowPattern = true;
            try
            {
                patternComparison = EncodePattern(items, lhsValue, env);
            }
            finally
            {
                _inRowPattern = false;
            }
            var patternGated = new List<GatedCheck>();
            for (int i = bodyCalleeEnd; i < _calleeCheckAssumptions.Count; i++)
                patternGated.Add(new GatedCheck(_calleeCheckFloors[i], _calleeCheckAssumptions[i]));
            regions.Add(new DefectRegion(
                patternStart, _exprEncoder.OverflowObligations.Count, passedRowChecks, patternGated));
        }
        else
        {
            if (expectation.EqualityValue is null)
            {
                throw new EncoderUnknownException("expectation has no comparable value");
            }

            var rhsStart = _exprEncoder.OverflowObligations.Count;
            rhsValue = Encode(
                expectation.EqualityValue, env,
                _analysis.BaseTypeName(Function.ReturnType));
            regions.Add(new DefectRegion(rhsStart, _exprEncoder.OverflowObligations.Count, empty, emptyGated));

            if (CompareCalleeRejections)
                return CompareCalls(
                    assertion, calleeMark, bodyCalleeEnd, lhsValue, rhsValue,
                    rowPreconditions, trackedRowPreconditions, regions);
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

        var comparison = patternComparison ?? BuildComparison(lhsValue, rhsValue!, expectation.ComparisonOp);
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

    private RowEncoding EncodeRejectsRow(
        VerifyAssertion assertion,
        AstNode rejected,
        Environment callEnv,
        List<(BoolExpr When, string? Kind)> bodyArms,
        int calleeMark,
        IReadOnlyList<BoolExpr> landingPreconditions,
        IReadOnlyList<UnsatCoreAssumption> trackedLandingPreconditions,
        List<DefectRegion> regions)
    {
        if (CompareCalleeRejections)
            throw new EncoderUnknownException("a `rejects` row is not a comparison of two calls");
        if (RejectionForms.Resolve(rejected) is { HasPayload: true })
            throw new EncoderUnknownException("the `rejects` row states a payload, which the SMT tier does not compare");
        var channels = RejectionChannels.Of(Function, _analysis.RejectionDomains);
        _channelFrames.Add((channels, ScopeOf(Function)));
        string? wanted;
        var arms = new List<(BoolExpr When, string? Kind)>();
        try
        {
            wanted = KindIdentity(rejected);
            BoolExpr passed = _ctx.MkTrue();
            foreach (var check in Function.Checks)
            {
                if (Encode(check.Condition, callEnv) is not BoolExpr holds)
                    throw new EncoderUnknownException("`check` precondition did not encode as Boolean");
                arms.Add((_ctx.MkAnd(passed, _ctx.MkNot(holds)), KindIdentity(check.RejectsExpr)));
                passed = _ctx.MkAnd(passed, holds);
            }
            foreach (var arm in bodyArms)
                arms.Add((_ctx.MkAnd(passed, arm.When), arm.Kind));
        }
        finally
        {
            _channelFrames.RemoveAt(_channelFrames.Count - 1);
        }
        if (wanted is null)
            throw new EncoderUnknownException("the `rejects` row names a rejection the function's clause does not carry");

        var first = new List<BoolExpr>();
        BoolExpr earlier = _ctx.MkFalse();
        foreach (var arm in arms)
        {
            if (string.Equals(arm.Kind, wanted, StringComparison.Ordinal))
                first.Add(_ctx.MkAnd(_ctx.MkNot(earlier), arm.When));
            earlier = _ctx.MkOr(earlier, arm.When);
        }
        var comparison = Disjoin(first);

        var preconditions = new List<BoolExpr>(landingPreconditions);
        var tracked = new List<UnsatCoreAssumption>(trackedLandingPreconditions);
        if (_calleeCheckAssumptions.Count > calleeMark)
        {
            preconditions.AddRange(
                _calleeCheckAssumptions.GetRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark));
            _calleeCheckAssumptions.RemoveRange(calleeMark, _calleeCheckAssumptions.Count - calleeMark);
            _calleeCheckFloors.RemoveRange(calleeMark, _calleeCheckFloors.Count - calleeMark);
            _calleeCheckSources.RemoveRange(calleeMark, _calleeCheckSources.Count - calleeMark);
            _calleeCheckOwners.RemoveRange(calleeMark, _calleeCheckOwners.Count - calleeMark);
            tracked.AddRange(
                _calleeCheckEvidence.GetRange(calleeMark, _calleeCheckEvidence.Count - calleeMark));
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

    private BoolExpr EncodePattern(IReadOnlyList<VerifyPatternItem> items, Expr result, Environment env)
    {
        var resultType = _analysis.BaseTypeName(Function.ReturnType);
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
        VerifyAssertion assertion,
        int calleeMark,
        int bodyCalleeEnd,
        Expr lhsValue,
        Expr rhsValue,
        List<BoolExpr> ownChecks,
        List<UnsatCoreAssumption> trackedOwnChecks,
        List<DefectRegion> regions)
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

        var comparison = BuildComparison(lhsValue, rhsValue, assertion.Expected.ComparisonOp);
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

    private (string Key, RejectionKind? Kind, IReadOnlyList<AstNode> Payload) CalleeRejection(
        CheckClause check, string owner, int position)
    {
        if (RejectionForms.Resolve(check.RejectsExpr) is not { } form)
            return ($"#{position}", null, []);
        var kind = _functionsByName.TryGetValue(owner, out var callee)
            ? KindIn(RejectionChannels.Of(callee, _analysis.RejectionDomains), form, ScopeOf(callee))
            : null;
        if (kind is null)
            return ($"#{position}", null, form.PositionalPayload ?? form.NamedPayload?.Select(a => a.Value).ToList() ?? []);
        return (kind.Identity, kind, RejectionForms.PayloadOf(form, kind)
            ?? throw new EncoderUnknownException("a callee's rejection does not write one payload value per field"));
    }

    private BoolExpr? SamePayload(
        RejectionKind? kind,
        IReadOnlyList<(BoolExpr First, IReadOnlyList<AstNode> Payload, Environment Frame)> left,
        IReadOnlyList<(BoolExpr First, IReadOnlyList<AstNode> Payload, Environment Frame)> right)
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
                declared));
        }
        return Conjoin(equalities);
    }

    private Expr FirstFailurePayload(
        IReadOnlyList<(BoolExpr First, IReadOnlyList<AstNode> Payload, Environment Frame)> failures,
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

    private void RefuseSlotMismatch(Expr written, ParamDecl slot, string what, AstNode? source = null) =>
        RefuseSlotMismatch(written, slot.Type, $"parameter `{slot.Name}`", what, source);

    private void RefuseSlotMismatch(
        Expr written, TypeRef slotType, string slotDescription, string what, AstNode? source = null)
    {
        var slotBase = _analysis.BaseTypeName(slotType);
        var slotIsTimeline = SmtTypeMapping.IsTimelineName(slotBase);
        var writtenBase = source is null ? _exprEncoder.BaseTypeOf(written)
            : TableBaseOf(_hir)(source) ?? _exprEncoder.BaseTypeOf(written);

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

    private BoolExpr BuildComparison(Expr lhs, Expr rhs, string op)
    {
        var rowType = _analysis.BaseTypeName(Function.ReturnType);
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

    private Expr EncodeFunctionBody(FunctionDecl fn, Environment env)
    {
        if (fn.Body is null)
        {
            throw new EncoderUnknownException(
                $"call to `{fn.Name}` is not encoded by the SMT expression encoder: it has no "
                + "body to inline");
        }
        var framed = _rejectionArms is not null;
        var channels = framed ? RejectionChannels.Of(fn, _analysis.RejectionDomains) : null;
        if (framed)
            _channelFrames.Add((channels!, ScopeOf(fn)));
        _bodyDepth++;
        try
        {
            var value = EncodeBlock(fn.Body, env, _analysis.BaseTypeName(fn.ReturnType))
                ?? throw new EncoderUnknownException(
                    $"`{fn.Name}` rejects on every path, so the tier has no value to compare");
            if (channels is { IsEmpty: false })
                RefuseUnmodelledLandings(fn, channels);
            return value;
        }
        finally
        {
            _bodyDepth--;
            if (framed)
                _channelFrames.RemoveAt(_channelFrames.Count - 1);
        }
    }

    private void RefuseUnmodelledLandings(FunctionDecl fn, ChannelSet channels)
    {
        foreach (var landing in LandingSites.InFunction(fn, _analysis))
            if (!_modelledLandings.Contains(landing.Node)
                && RejectionChannels.AcceptedAt(channels, landing.Type, landing.Declaring, _analysis).Count > 0)
                throw new EncoderUnknownException(
                    $"a landing at `{landing.Type.Name}` that rejects is in a position the SMT tier does not encode");
    }

    private Expr? EncodeBlock(Block block, Environment env, string? resultBaseType = null)
    {
        return EncodeBlock(block, env.Fork(), resultBaseType, startIndex: 0);
    }

    private string? KindIdentity(AstNode written)
    {
        if (_channelFrames.Count == 0 || RejectionForms.Resolve(written) is not { } form)
            return null;
        var (channels, scope) = _channelFrames[^1];
        return KindIn(channels, form, scope)?.Identity;
    }

    private static RejectionKind? KindIn(ChannelSet channels, RejectionForm form, RejectionScope scope) =>
        RejectionHeads.Judge(form, channels, scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
            ? kind
            : null;

    private RejectionScope ScopeOf(FunctionDecl function)
    {
        if (_scopes.TryGetValue(function, out var cached))
            return cached;
        var declaring = _analysis.VisibleModules.FirstOrDefault(module =>
            module.Declarations.Any(declaration => ReferenceEquals(declaration, function))) ?? _analysis.Module;
        var scope = ReferenceEquals(declaring, _analysis.Module)
            ? _analysis.RejectionScope
            : RejectionScope.For(declaring, _analysis.VisibleModules.ToList());
        _scopes[function] = scope;
        return scope;
    }

    private void RecordLandingRejections(AstNode value, Expr encoded)
    {
        if (_inRowPattern && LandingSites.RecordLandingAt(value, _analysis) is { } built)
            throw new EncoderRefusalException(
                $"the `is {{ … }}` row builds `{built.Declaring.Name}.{built.Record.Name}`, a record with checks, "
                + $"at line {value.Location.Line}, column {value.Location.Column}: the SMT tier does not model a "
                + "check that rejects the row there",
                VerificationFailureReason.RefusedOperator);
        if (_rejectionArms is null || _channelFrames.Count == 0)
            return;
        var channels = _channelFrames[^1].Channels;
        var guard = _exprEncoder.CurrentPathGuard();
        foreach (var (type, declaring) in LandingSites.TypesAt(value, _analysis))
        {
            var accepted = RejectionChannels.AcceptedAt(channels, type, declaring, _analysis);
            if (accepted.Count == 0)
                continue;
            _modelledLandings.Add(value);
            var checkEnv = new Environment();
            if (type.IsRecord)
                foreach (var field in type.Fields)
                    checkEnv.Bind(field.Name, _exprEncoder.Project(encoded, field.Name));
            else
                checkEnv.Bind("value", encoded);
            BoolExpr passed = _ctx.MkTrue();
            var scope = RejectionScope.For(declaring, _analysis.VisibleModules.ToList());
            foreach (var check in type.Checks)
            {
                if (Encode(check.Condition, checkEnv) is not BoolExpr holds)
                    throw new EncoderUnknownException("a check at a landing did not encode as Boolean");
                var kind = AliasRejectionKinds.KindOf(check, declaring.Name, type, scope);
                var carried = kind is null ? null : accepted.FirstOrDefault(k => k.SameAs(kind));
                if (carried is not null)
                {
                    var fails = _ctx.MkAnd(passed, _ctx.MkNot(holds));
                    _rejectionArms.Add((guard is null ? fails : _ctx.MkAnd(guard, fails), carried.Identity));
                    _rejectionArmLines?.Add((_inlinedCallees.Count == 0 ? null : _inlinedCallees[^1], value.Location.Line));
                }
                passed = _ctx.MkAnd(passed, holds);
            }
        }
    }

    private Expr? EncodeBlock(
        Block block,
        Environment localEnv,
        string? resultBaseType,
        int startIndex)
    {
        for (var index = startIndex; index < block.Statements.Count; index++)
        {
            var stmt = block.Statements[index];
            switch (stmt)
            {
                case LetStatement let:
                    var bound = Encode(
                        let.Value,
                        localEnv,
                        let.TypeAnnotation is { } annotated
                            ? _analysis.BaseTypeName(annotated)
                            : null);
                    localEnv.Bind(let.Name, bound);
                    break;
                case ReturnStatement ret:
                {
                    return Encode(ret.Value, localEnv, resultBaseType);
                }
                case RejectStatement reject when _rejectionArms is not null && _channelFrames.Count > 0:
                    // The path leaves as the rejection; its value is never read.
                    _rejectionArms.Add((_exprEncoder.CurrentPathGuard() ?? _ctx.MkTrue(), KindIdentity(reject.Error)));
                    _rejectionArmLines?.Add((_inlinedCallees.Count == 0 ? null : _inlinedCallees[^1], reject.Location.Line));
                    return null;
                case IfStatement ifs:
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
                        thenE = EncodeBlock(ifs.ThenBlock, localEnv, resultBaseType);
                    }
                    finally { _exprEncoder.PopPathGuard(); }

                    _exprEncoder.PushPathGuard((BoolExpr)_ctx.MkNot(bcond), conditionLine);
                    Expr? elseE;
                    try
                    {
                        _exprEncoder.OutcomeEntered?.Invoke(
                            OutcomeKey.At(ifs.Location, BranchSiteKind.If, 0), null, []);
                        elseE = ifs.ElseBlock is { } elseBlock
                            ? EncodeBlock(elseBlock, localEnv, resultBaseType)
                            : EncodeBlock(block, localEnv.Fork(), resultBaseType, index + 1);
                    }
                    finally { _exprEncoder.PopPathGuard(); }

                    if (thenE is null || elseE is null)
                        return thenE ?? elseE;
                    return _exprEncoder.Ite(bcond, thenE, elseE);
                default:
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
        return _exprEncoder.Encode(node, env.Table, expectedBaseType);
    }

    private Expr EncodeProofOnlyNode(AstNode node, IReadOnlyDictionary<string, Expr> envTable)
    {
        var env = Environment.Wrap(envTable);
        return node switch
        {
            CallExpr call => EncodeCall(call, env),
            ItExpr subject when SubjectApplied(subject) is { } applied => EncodeFunctionCall(subject, applied, [], env),
            ReturnStatement ret => Encode(ret.Value, env),
            Block block => EncodeBlock(block, env)
                ?? throw new EncoderUnknownException("the expression block rejects on every path"),
            _ => throw new EncoderUnknownException(
                $"expression form `{node.GetType().Name}` is not encoded"),
        };
    }

    private Expr EncodeMemberIntrinsic(
        MemberAccessExpr member, IReadOnlyList<AstNode> arguments, Environment env)
    {
        switch (member.MemberName)
        {
            case "sort" when arguments.Count == 2:
                throw new EncoderRefusalException(
                    "`sort` with linguistic collation is refused: the host supplies the collation table, and the proof tier has no pinned table to encode",
                    VerificationFailureReason.RefusedOperator);

            case "take" when arguments.Count == 1:
                return _ctx.MkExtract(
                    AsSequence(member.Object, env, "take"),
                    _ctx.MkInt(0),
                    AsInteger(arguments[0], env, "take"));

            case "drop" when arguments.Count == 1:
            {
                var seq = AsSequence(member.Object, env, "drop");
                var count = AsInteger(arguments[0], env, "drop");
                var remaining = (IntExpr)_ctx.MkSub(_ctx.MkLength(seq), count);
                var rest = _ctx.MkExtract(seq, count, remaining);
                return _ctx.MkITE(_ctx.MkLe(count, _ctx.MkInt(0)), seq, rest);
            }

            case "daysUntil" when arguments.Count == 1:
                return _ctx.MkSub(
                    AsInteger(arguments[0], env, "daysUntil"),
                    AsInteger(member.Object, env, "daysUntil"));

            case string refusing when SmtExprEncoder.RefusalReasonFor(refusing) is { } reason:
                throw new EncoderRefusalException($"`{refusing}` is refused: {reason}", VerificationFailureReason.RefusedOperator);

            default:
                throw new EncoderUnknownException(
                    $"member call `{member.MemberName}` is not encoded");
        }
    }

    private SeqExpr AsSequence(AstNode receiver, Environment env, string member) =>
        Encode(receiver, env) is { Sort: SeqSort } encoded
            ? (SeqExpr)encoded
            : throw new EncoderRefusalException(
            $"`{member}` is refused: its receiver does not encode as a sequence, so the "
            + "sequence theory this member is discharged under does not apply",
            VerificationFailureReason.RefusedOperator);

    private IntExpr AsInteger(AstNode argument, Environment env, string member) =>
        Encode(argument, env) as IntExpr
        ?? throw new EncoderRefusalException(
            $"`{member}` is refused: its count does not encode as an integer",
            VerificationFailureReason.RefusedOperator);

    private Expr EncodeCall(CallExpr call, Environment env)
    {
        if (_hir.Owning(call).ReceiverFunctionCall(call) is var (function, receiverArguments))
            return EncodeFunctionCall(call, function.Name, receiverArguments, env);

        if (call.Target is MemberAccessExpr memberTarget)
            return EncodeMemberIntrinsic(memberTarget, call.Arguments, env);

        var name = call.Target switch
        {
            IdentifierExpr i => i.Name,
            QualifiedIdentifierExpr q => q.Parts[^1],
            ItExpr subject when SubjectApplied(subject) is { } applied => applied,
            _ => throw new EncoderUnknownException("call target is not a name"),
        };
        return EncodeFunctionCall(call, name, call.Arguments, env);
    }

    /// <summary>The name of the function the subject <c>it</c> of a row applies, or null when it applies none.</summary>
    private string? SubjectApplied(ItExpr subject) =>
        _hir.SymbolOf(subject) is BoundDeclarationSymbol { Name: var name } ? name
            : _hir.SubjectReadByName(subject);

    /// <summary>A call of the function named <paramref name="name"/> with <paramref name="arguments"/> in its
    /// parameter order, its body inlined over them. <paramref name="call"/> is the call, or the bare <c>it</c> that
    /// applies a function taking no arguments.</summary>
    private Expr EncodeFunctionCall(AstNode call, string name, IReadOnlyList<AstNode> arguments, Environment env)
    {

        var foreign = _analysis.ForeignCheckOwner(call);
        if (arguments.Count == 1 && call is CallExpr { Target: var target } && _analysis.AliasCall(target) is { } aliasPlan
            && (foreign is null || _analysis.NamesAliasIn(target, aliasPlan.AliasType, foreign)))
            return Encode(arguments[0], env, _analysis.BaseTypeName(aliasPlan.AliasType));

        if (_functionsByName.ContainsKey(name) && foreign is not null)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` is not encoded by the SMT expression encoder: a check of another module "
                + $"makes it, and this module's `{name}` is not that function");
        }

        if (!_functionsByName.TryGetValue(name, out var callee))
        {
            throw new EncoderUnknownException(
                $"call to `{name}` is not encoded by the SMT expression encoder: no function of "
                + "this module answers that name");
        }

        if (callee.Params.Count != arguments.Count)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` has {arguments.Count} arg(s); expected {callee.Params.Count}");
        }

        var callEnv = new Environment();
        for (int i = 0; i < callee.Params.Count; i++)
        {
            var argSlot = _analysis.BaseTypeName(callee.Params[i].Type);
            var argExpr = Encode(arguments[i], env, argSlot);
            RefuseSlotMismatch(argExpr, callee.Params[i], $"argument {i + 1} to `{callee.Name}`", arguments[i]);
            BindIntoSlot(argExpr, callee.Params[i].Type, callee.Params[i].Name);
            callEnv.Bind(callee.Params[i].Name, argExpr);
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
                _exprEncoder.CurrentPathGuard(), _calleeCheckEvidence, _calleeCheckSources, callee.Name);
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

    private SmtExprEncoder.IntWidth BindIntoSlot(Expr written, TypeRef slotType, string slotName) =>
        BindIntoSlot(written, ScopeType.Of(slotType), slotName);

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
