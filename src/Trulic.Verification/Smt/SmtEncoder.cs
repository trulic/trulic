using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;
using BindingSymbol = Trulic.Compiler.Analysis.Binding.Symbol;

namespace Trulic.Verification.Smt;

/// <summary>
/// Encodes universal claims as typed Z3 obligations. <see cref="SmtExprEncoder"/>
/// owns numeric operations and their definedness; ADR-0044 governs evidence
/// admission over the Real overapproximation of Rational.
/// </summary>
internal sealed partial class SmtEncoder : IDisposable
{
    private readonly Context _ctx;

    // Null on the module-VC tier, which discharges no forall row. Every member
    // that reads it is a proof-row path; `Function` states that rather than
    // dereferencing null.
    private readonly FunctionDecl? _function;

    // The proof tier creates its own context and disposes it; the module-VC
    // tier lends one it already owns, and disposing it here would close the
    // generator's solver out from under it.
    private readonly bool _ownsContext;

    // Callee names currently being inlined. Trulic bans recursion (#278), so
    // this is defence against malformed source rather than a real cycle — but
    // an unguarded inliner would not terminate on one, and a stack overflow is
    // not a verdict. Mirrors `ProofRefusalPredicate`'s own visiting set.
    private readonly HashSet<string> _inlining = new(StringComparer.Ordinal);

    private readonly Dictionary<string, FunctionDecl> _functionsByName;
    private readonly ModuleAnalysis _analysis;

    // The ways the body under encoding leaves as a rejection (#751), in the
    // order the body evaluates them: where each is reached, and the identity
    // of its kind (null where the kind does not resolve). Set while a row of a
    // rejecting function encodes its body, and while a row's `is { … }`
    // encodes; null elsewhere, where a `reject` stays out of the tier. A `reject` statement, and a landing whose check
    // the enclosing function's clause carries, each add one arm.
    private List<(BoolExpr When, string? Kind)>? _rejectionArms;

    // Set while a row's `is { … }` encodes. It runs after the body returns,
    // in no function's frame, so a record it builds rejects the row wherever
    // a check of the record fails, as the run reads it (#1592).
    private bool _inRowPattern;

    // Parallel to _rejectionArms while EncodeOutcomes runs, and null
    // otherwise: where each arm's rejection is (the inlined callee it is in,
    // null in the function itself, and its line), so a dead outcome's reason
    // can name the earlier rejection that made it dead (#1276).
    private List<(string? Callee, int Line)>? _rejectionArmLines;

    // The callees being inlined, outermost first: the last one is the body
    // the encoder is in, or none in the function itself.
    private readonly List<string> _inlinedCallees = new();

    // The channels of each function whose body is being encoded, innermost
    // last, with the scope of the module that declares it: a `reject` and a
    // landing are read against the clause of the body they are written in,
    // as the emitted code reads them.
    private readonly List<(ChannelSet Channels, RejectionScope Scope)> _channelFrames = new();

    // The rejection scope of each function's declaring module.
    private readonly Dictionary<FunctionDecl, RejectionScope> _scopes = new(ReferenceEqualityComparer.Instance);

    // The nodes whose landing the encoder modelled, so a landing it did not
    // reach (one in a `check`, or under a construct it does not encode)
    // refuses the row rather than proving it.
    private readonly HashSet<object> _modelledLandings = new(ReferenceEqualityComparer.Instance);
    // The shared expression substrate owns the operator / projection /
    // `/ 1` short-circuit logic. SmtEncoder layers proof-only constructs
    // (call inlining, ReturnStatement unwrapping) on top via the fallback
    // hook so there is one canonical encoding path for the corpus both
    // tiers share.
    private readonly SmtExprEncoder _exprEncoder;

    // Preconditions of inlined callees, collected during expression encoding
    // (EncodeCall) and folded into the antecedent by DischargeInternal — the
    // same deferred-collection shape as SmtExprEncoder.DomainAxioms. A call the
    // path guard gates contributes `guard ⇒ check` rather than `check`, so what
    // is assumed is true wherever the call is reached and nowhere else (#979).
    private readonly List<BoolExpr> _calleeCheckAssumptions = new();
    private readonly List<UnsatCoreAssumption> _calleeCheckEvidence = new();

    // Parallel to _calleeCheckAssumptions: the overflow-obligation index at which
    // each callee check becomes assumable — the count of obligations right AFTER
    // its own condition was encoded. A callee body obligation (index ≥ floor) is
    // guarded by the check; the check condition's own arithmetic (index < floor)
    // is not, so an overflow in the condition cannot vacuously excuse itself.
    private readonly List<int> _calleeCheckFloors = new();

    // Parallel to _calleeCheckAssumptions for the checks an inlined call
    // assumes: the clause, and the callee frame it was encoded in. A row that
    // compares two calls (CompareCalleeRejections) reads them to tell which
    // check rejects first, and with what payload.
    private readonly List<(CheckClause Clause, Environment Frame)> _calleeCheckSources = new();

    // Parallel to _calleeCheckAssumptions: the callee whose check each one
    // is, so a dead outcome's reason can name it (#1276).
    private readonly List<string> _calleeCheckOwners = new();

    // Runtime-width bounds (MIN_w ≤ x ≤ MAX_w) for every integer parameter /
    // forall binding. A parameter is already a valid `long`/`int` at runtime,
    // so an operation reading it back (`x - 0`) cannot overflow relative to it —
    // Z3 models it as unbounded ℤ and would otherwise report a spurious
    // overflow. Ordinary claims use these only for defect-freedom (ADR-0009).
    // Comparing faults also uses them in the goal: equivalence compares
    // the declared runtime domain. Rebuilt per discharge.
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
    private readonly List<BoolExpr> _representableInputBounds = new();

    // How many function bodies are being encoded now: 1 inside the function
    // under encoding, more inside an inlined callee.
    private int _bodyDepth;

    public SmtEncoder(FunctionDecl function, ModuleDecl module)
        : this(function, module, ModuleAnalysis.Build(module)) { }

    /// <summary>
    /// When set, a counter-example gives each shape or entity parameter as
    /// the values of its fields rather than as an opaque solver element, so
    /// the mutation equivalence check can turn it into a verify row (#922).
    /// Off by default: the proof tier renders a counter-example's bindings
    /// only.
    /// </summary>
    internal bool ResolveRecordWitnesses { get; init; }

    /// <summary>
    /// When set, a row compares two calls rather than a call and a value: the
    /// mutation equivalence check's <c>Original(params) == Candidate(params)</c>
    /// (#922). The checks of the functions each side inlines then decide
    /// whether that side rejects, so they are not assumed. The row holds when
    /// the two sides fault on the same inputs, and otherwise reject alike
    /// or return the same value. Assuming checks instead would compare the sides
    /// only where neither rejects, and a variant that rejects more would pass.
    /// </summary>
    internal bool CompareCalleeRejections { get; init; }

    /// <summary>
    /// When set, a discharge hands it every assumption its goal is implied
    /// by, before the goal is checked. The parity test reads it, to show that
    /// each one also bounds the reachability domain
    /// (<see cref="EncodeOutcomes"/>).
    /// </summary>
    internal Action<IReadOnlyList<BoolExpr>>? AntecedentSink { get; init; }

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups. Called
    /// from <see cref="ProofConjectureDispatcher.Run"/>, which constructs
    /// the analysis once per module so the encoder doesn't rebuild it for
    /// every forall block.
    /// </summary>
    internal SmtEncoder(FunctionDecl function, ModuleDecl module, ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        _function = function;
        _ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        _ownsContext = true;
        _functionsByName = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);
        _analysis = analysis;

        // Fallback handles the node forms the shared substrate doesn't
        // touch: call inlining (proof-only) and ReturnStatement unwrapping
        // for body inlining. The member-type resolver feeds the projection
        // encoder the declared field type so a member's range sort is sound
        // (#364) rather than guessed from the field name.
        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, analysis.MemberBaseTypeName, new DeclaredEqualityModel(analysis),
            analysis.MemberAliasChecks, new MatchVariantModel(analysis))
        {
            TableBase = TableBaseOf(analysis),
            TableWidens = TableWidensOf(analysis),
            ReadsAliasValue = AliasValueReadsOf(analysis),
            ReadsOptionPayload = analysis.Typed.Unwraps,
            ReadsVariant = VariantReadsOf(analysis),
            TableCase = TableCaseOf(analysis),
            BareUnion = PayloadCaseConstruction.TableUnionOf(analysis),
            CallsFunction = PayloadCaseConstruction.CallsOf(analysis),
            MemberReadRefusal = analysis.MemberReadRefusal,
            MemberRecordOf = analysis.MemberRecordOf,
            PatternAnalysis = analysis,
        };
        _exprEncoder.Encoded = RecordLandingRejections;
    }


    /// <summary>
    /// The same encoder, wired for the module-VC tier: call inlining over a
    /// context the CALLER owns, and no enclosing proof.
    /// </summary>
    /// <remarks>
    /// <para>One owner, two callers. A <c>check</c> clause that calls a
    /// same-module function reaches the identical inliner the proof tier uses —
    /// the fresh lexical frame, the argument and return slot rules (#836), the
    /// callee's own <c>check</c> clauses assumed under the path that reaches the
    /// call (#499, #979) — rather than a second implementation that would drift
    /// from it (#897).</para>
    /// <para><b>Where the callee's checks land is the one difference.</b> The
    /// proof tier collects them as assumptions it folds into the claim's
    /// antecedent, with the unsat-core evidence and the defect-freedom floors
    /// that only a proof has. The module-VC tier has no antecedent, so they are
    /// recorded as DOMAIN AXIOMS — the seam every module-VC discharge already
    /// drains (#500).</para>
    /// <para><b>Why assuming them is sound there.</b> A <c>check</c> says the
    /// callee returns only for arguments that satisfy it, so the inlined value
    /// EXISTS only where they hold. On the existential VC a <c>check</c>
    /// clause discharges, that makes the assumption a narrowing: the search
    /// runs over values the type can actually hold, and dropping it would admit
    /// a witness the runtime rejects and report an uninhabited type INHABITED.
    /// On the universal decision-table VCs it is the same fact on the
    /// antecedent side: coverage and reachability are asked of the inputs the
    /// table can be evaluated on, so an input the callee rejects is outside the
    /// question rather than an uncovered gap.</para>
    /// </remarks>
    /// <param name="memberType">The generator's own member-type resolver where
    /// it has one, so wiring the inliner in changes no projection range it
    /// already resolved. Defaults to the analysis's.</param>
    /// <param name="memberChecks">The same, for the refined-alias axioms (#946):
    /// a generator that passed none keeps passing none, so no axiom appears
    /// that was not there before.</param>
    /// <remarks>
    /// Answers with the EXPRESSION encoder, not the encoder that wires it: the
    /// wiring owns no context and nothing to close, and its lifetime is the
    /// fallback delegate the expression encoder holds. Handing back a
    /// disposable no caller may dispose is the shape that goes wrong the day a
    /// second field joins it.
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "A module-VC encoder borrows the caller's context and creates none, so "
            + "its Dispose closes nothing. It is kept alive by the fallback delegate the returned "
            + "expression encoder holds, and it dies with it.")]
    internal static SmtExprEncoder ForModuleVc(
        Context ctx,
        ModuleAnalysis analysis,
        Func<string, string, string?>? memberType = null,
        Func<string, string, IReadOnlyList<CheckClause>>? memberChecks = null,
        bool withMemberChecks = true,
        ModuleDecl? roundingIn = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(analysis);
        return new SmtEncoder(
            ctx,
            analysis,
            memberType ?? analysis.MemberBaseTypeName,
            withMemberChecks ? memberChecks ?? analysis.MemberAliasChecks : null,
            roundingIn)._exprEncoder;
    }

    private SmtEncoder(
        Context ctx,
        ModuleAnalysis analysis,
        Func<string, string, string?> memberType,
        Func<string, string, IReadOnlyList<CheckClause>>? memberChecks,
        ModuleDecl? roundingIn)
    {
        _function = null;
        _ctx = ctx;
        _ownsContext = false;
        _functionsByName = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);
        _analysis = analysis;
        _exprEncoder = new SmtExprEncoder(
            _ctx, EncodeProofOnlyNode, memberType, new DeclaredEqualityModel(analysis),
            memberChecks, new MatchVariantModel(analysis))
        {
            TableBase = TableBaseOf(analysis),
            TableWidens = TableWidensOf(analysis),
            ReadsAliasValue = AliasValueReadsOf(analysis),
            ReadsOptionPayload = analysis.Typed.Unwraps,
            ReadsVariant = VariantReadsOf(analysis),
            // The landing proof gate (#751) reads the host's rounding: an
            // inexact `+ - *`, a `/` and a `rounded … to N` are rounded values
            // (R2.11). Every other module-VC family keeps exact arithmetic.
            TableCase = TableCaseOf(analysis),
            BareUnion = PayloadCaseConstruction.TableUnionOf(analysis),
            CallsFunction = PayloadCaseConstruction.CallsOf(analysis),
            MemberReadRefusal = analysis.MemberReadRefusal,
            MemberRecordOf = analysis.MemberRecordOf,
            PatternAnalysis = analysis,
        };
        _exprEncoder.Encoded = RecordLandingRejections;
    }

    /// <summary>Whether a dotted name is a union's case by the typed table,
    /// whatever value its head also names: <c>Phase.Open</c> beside a field
    /// <c>Phase: Phase</c> is the case (Codex round 3 on #1286).</summary>
    private static Func<QualifiedIdentifierExpr, bool> VariantReadsOf(ModuleAnalysis analysis) =>
        path => analysis.Typed.SymbolOf(path) is BindingSymbol.Variant;

    /// <summary>Whether a member read takes <c>Value</c> off an alias, by the
    /// typed table: a <see cref="MemberAccessExpr"/> by the type of its
    /// object, and a dotted path by the type of the receiver its first
    /// <c>parts</c> span. A receiver the table does not type reads as a
    /// field.</summary>
    internal static Func<AstNode, int, bool> AliasValueReadsOf(ModuleAnalysis analysis) => (node, parts) =>
    {
        var receiver = node switch
        {
            MemberAccessExpr { MemberName: "Value" } member => analysis.Typed.TypeOf(member.Object),
            QualifiedIdentifierExpr path when path.Parts[parts] == "Value" && parts == path.Parts.Count - 1 =>
                analysis.Typed.SymbolOf(path) is Trulic.Compiler.Analysis.Binding.Symbol.Member { Owner: var owner } ? owner : null,
            QualifiedIdentifierExpr path when path.Parts[parts] == "Value" && parts >= 1 =>
                analysis.Typed.PathPrefixTypeOf(path.Location, parts),
            _ => null,
        };
        return receiver is not null
            && analysis.ResolveBaseType(receiver) is { AliasHops: >= 1 }
            && !analysis.DeclaresMember(receiver, "Value");
    };

    /// <summary>The typed table's built-in base for a node of the module the
    /// analysis typed. A node is matched by reference only, so an inlined
    /// callee from another module never reads this module's entries.</summary>
    private static Func<AstNode, string?> TableBaseOf(ModuleAnalysis analysis) => node =>
        Trulic.Compiler.Analysis.Binding.ExpressionTypes.BuiltInBaseName(analysis.Typed.RecordedTypeOf(node), analysis);

    /// <summary>Whether the typed table records that a node of the module
    /// the analysis typed widens an <c>Integer</c> to the <c>Decimal</c> its
    /// slot holds (#1241, AC4): the conversion the emitter spells as a cast,
    /// which the encoder states as <c>to_real</c>. Matched by reference only,
    /// as <see cref="TableBaseOf"/> is.</summary>
    internal static Func<AstNode, bool> TableWidensOf(ModuleAnalysis analysis) => node =>
        analysis.Typed.RecordedConversionOf(node) is var conversion
        && (Widens(conversion)
            || conversion is Trulic.Compiler.Analysis.Binding.Conversion.Path(var first, var then)
               && (Widens(first) || Widens(then)));

    /// <summary>The case of a union the typed table records that a node of
    /// the module the analysis typed fills at its slot (#1241, D8), by the
    /// union's base name and the case's name, after any step that reaches the
    /// case's type. Matched by reference only, as <see cref="TableBaseOf"/> is.</summary>
    internal static Func<AstNode, (string Union, string Case)?> TableCaseOf(ModuleAnalysis analysis) => node =>
        analysis.Typed.RecordedConversionOf(node) switch
        {
            Trulic.Compiler.Analysis.Binding.Conversion.ToCase toCase =>
                (analysis.BaseTypeName(toCase.Union.Type), toCase.Case),
            Trulic.Compiler.Analysis.Binding.Conversion.Path(_, Trulic.Compiler.Analysis.Binding.Conversion.ToCase toCase) =>
                (analysis.BaseTypeName(toCase.Union.Type), toCase.Case),
            _ => null,
        };

    private static bool Widens(Trulic.Compiler.Analysis.Binding.Conversion? conversion) =>
        conversion is Trulic.Compiler.Analysis.Binding.Conversion.Widen { From: "Integer", To: "Decimal" };

    /// <summary>The proof this encoder was built for, or a stated failure when
    /// it was built for the module-VC tier, which has none.</summary>
    private FunctionDecl Function => _function
        ?? throw new InvalidOperationException(
            "this encoder was built for the module-VC tier, which discharges no proof row "
            + "and has no enclosing function.");

    public Context Context => _ctx;

    /// <summary>
    /// Discharge attempt result. <see cref="Status"/> mirrors the four-state
    /// model used across the verification cluster. <see cref="Reason"/> is the
    /// failure classification for non-<c>Verified</c> outcomes (why the proof
    /// was disproven / could not be discharged); <see cref="Witness"/> is the
    /// structured counter-example on <see cref="DischargeStatus.Failed"/>,
    /// rendered by <see cref="WitnessPrettyPrinter"/> for the LSP / CLI failure
    /// surfaces. Both are null on <see cref="DischargeStatus.Verified"/>.
    /// <see cref="Defect"/> is Z3's model of a reachable defect on a
    /// <see cref="DischargeStatus.Refused"/> result, for the run to confirm.
    /// </summary>
    public readonly record struct DischargeResult(
        DischargeStatus Status,
        string? Detail,
        VerificationFailureReason? Reason = null,
        WitnessModel? Witness = null,
        ProofEvidenceReport? ProofEvidence = null,
        DefectCounterexample? Defect = null);

    /// <summary>
    /// A defect-freedom obligation Z3 found violated (ADR-0009): the defect,
    /// the failure to report when the run meets that defect at Z3's input,
    /// and the input.
    /// </summary>
    public readonly record struct DefectCounterexample(DefectKind Kind, string Detail, WitnessModel? Witness);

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
            // A written term cannot carry its slot's runtime-width obligation
            // (#838), so the ADR-0009 side-conditions of everything computed
            // from that slot are unrecorded rather than discharged. Refuse
            // instead of reporting the vacuous `Verified` that leaves.
            return new DischargeResult(DischargeStatus.Refused, ex.Message,
                VerificationFailureReason.DefectFreedomUnproven);
        }
        catch (EncoderRefusalException ex)
        {
            if (ex.Reason == VerificationFailureReason.OperationalResourceFailure)
                return new DischargeResult(DischargeStatus.Unverified, ex.Message, ex.Reason);
            // A deliberate decline, not a gap in the translator, so it Refuses
            // rather than discharging against a sort whose `=` is not the
            // declared equality (#367). The reason comes from the SITE, which
            // is the only place that knows what it declined: an `==` the
            // encoder cannot expand reports `EqualityInexpressible`, and an
            // ordering, a projection, an operand or a slot reports
            // `RefusedOperator` (#897). Reading it off the exception TYPE made
            // every one of them an equality.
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

    /// <summary>
    /// Asks Z3 for one input in a claim's domain (#1049): the bindings' checks
    /// and <c>where</c> clause hold, each input is a value its type holds at
    /// run time, and some row's preconditions hold and its body does not
    /// reject, so that row runs. A model that leans on a rounding the host
    /// would not compute is no answer. The
    /// cross-check asks only when no sample of a proven claim ran in the
    /// domain. <see cref="DischargeStatus.Failed"/> carries the input as its
    /// witness, <see cref="DischargeStatus.Verified"/> means no such input
    /// exists, so the claim holds vacuously, and any other status means Z3
    /// could not tell.
    /// </summary>
    internal DischargeResult FindDomainInput(ForallBlock proof)
    {
        _findDomainInput = true;
        try { return Discharge(proof); }
        finally { _findDomainInput = false; }
    }

    private bool _findDomainInput;

    /// <summary>A resource limit for the domain query alone, so a test can
    /// make Z3 give up on it as a loaded machine would; zero is the default
    /// bound.</summary>
    private static readonly System.Threading.AsyncLocal<uint> DomainQueryRlimit = new();

    internal static IDisposable LimitDomainQuery(uint rlimit)
    {
        DomainQueryRlimit.Value = rlimit;
        return new DomainQueryLimitScope();
    }

    private sealed class DomainQueryLimitScope : IDisposable
    {
        public void Dispose() => DomainQueryRlimit.Value = 0;
    }

    private DischargeResult DomainInput(
        IReadOnlyList<BoolExpr> assumptions, IReadOnlyList<RowEncoding> rows, IReadOnlyList<BoolExpr> goals,
        Expr[] evaluations, ForallBlock proof, IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields,
        IReadOnlyList<UnionInput> unionInputs, IReadOnlyList<RecordInput> recordInputs)
    {
        using var solver = SolverBounds.NewSolver(_ctx, DomainQueryRlimit.Value);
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

    /// <summary>The inputs a row runs on: its preconditions hold and the body
    /// does not reject (#751), as the run reads a row.</summary>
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
        // Discharge may be called more than once on the same encoder; a
        // previous proof's callee assumptions must not leak into this one.
        // (The expression encoder's domain axioms are universally-true facts
        // and de-duplicated, so they carry over safely.)
        _calleeCheckAssumptions.Clear();
        _calleeCheckEvidence.Clear();
        _calleeCheckFloors.Clear();
        _calleeCheckSources.Clear();
        _calleeCheckOwners.Clear();
        _inputWidthBounds.Clear();
        _representableInputBounds.Clear();
        // The obligation list is per-discharge too, and it is the one piece of
        // that state the expression encoder owns: a previous proof's terms are
        // not part of this goal, so leaving them would refuse this claim for a
        // hazard it does not have.
        _exprEncoder.DropObligationsSince(0);
        var fieldReadMark = _exprEncoder.InputFieldReadCount;

        var env = new Environment();

        foreach (var binding in proof.Bindings)
        {
            var resolvedType = ForallBindingTypes.Resolved(binding, _analysis.Typed);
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
            SeedInputBaseType(z3Const, resolvedType);
            AddInputWidthBound(z3Const, bindWidth);
            AddRepresentableInputBound(z3Const, resolvedType);
            env.Bind(binding.Name, z3Const);
        }

        var unionInputs = UnionInputs(proof, env);

        // Antecedents restrict the quantified domain to inputs the claim is
        // actually about. Everything gathered here is assumed true when the
        // goal is checked, so the proof holds iff the goal holds for every
        // input satisfying all of them.
        var assumptions = new List<BoolExpr>();
        var trackedAssumptions = new List<UnsatCoreAssumption>();
        // Goal side AND, through `DischargeDefectFreedom(assumptions, …)`,
        // defect-freedom side. One list, one place — a timeline domain
        // (ADR-0029) and a Decimal value bound (#910) are one question, and the
        // list is named for the question rather than for either answer.
        assumptions.AddRange(_representableInputBounds);

        // Two of the three positions the claim's DOMAIN is stated in — the
        // `where` clause and each binding's refined-alias `check` clauses —
        // and it excludes every input on which its own antecedent raises a
        // defect (§6.9.3). Both are marked here so both are answered by that
        // one rule; the third, a projected FIELD's alias checks, is reached
        // during row and body encoding and is answered where it is built,
        // in `SmtExprEncoder`.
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

            // #458(b) — assume the refined-alias `check` constraints carried by
            // each forall binding's type. `type Quantity: Integer
            // check value > 0` restricts `q: Quantity` to positive integers;
            // the encoder must assert `q > 0` or Z3 returns impossible
            // counter-examples like `q = -1` the type excludes.
            AssumeBindingAliasChecks(proof, env, assumptions, trackedAssumptions);

            AssumeAntecedentObligations(antecedentMark, assumptions);
        }
        finally
        {
            // The call above empties this slice on the normal path. On an early
            // exit it did not run, and the opening `Clear`s do not cover the
            // obligation list, so a second discharge on this encoder would
            // inherit a half-encoded antecedent's obligations.
            _exprEncoder.DropObligationsSince(antecedentMark);
        }

        // Everything a row's encoding adds beyond this mark is scoped to that
        // row's preconditions (ADR-0009, avoiding cross-row precondition
        // leakage). The antecedent's own obligations are gone from the list —
        // they became assumptions above — so this slice starts empty.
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
        var recordFields = EncodeRecordFields(proof, env);
        var recordInputs = RecordInputs(proof, env, unionInputs, fieldReadMark);

        BoolExpr conjunction = goals.Count switch
        {
            0 => _ctx.MkTrue(),
            1 => goals[0],
            _ => _ctx.MkAnd(goals.ToArray()),
        };

        // #499 — inlined callees' preconditions from the `where` clause's own
        // calls. Assertion-row callee preconditions were consumed per row in
        // EncodeAssertion (a row's precondition must not restrict another
        // row's domain); anything left here was generated encoding `where`,
        // whose evaluation is a global antecedent already.
        assumptions.AddRange(_calleeCheckAssumptions);
        trackedAssumptions.AddRange(_calleeCheckEvidence);

        // #500 — domain axioms accumulated while encoding (e.g. `Length >= 0`
        // for a `.Length` projection encoded as an uninterpreted function) are
        // universally-true facts about the world, so they belong on the
        // assumption side. Gathered after goal encoding so projections in the
        // goals contribute their axioms too.
        assumptions.AddRange(_exprEncoder.DomainAxioms);
        if (CompareCalleeRejections)
            assumptions.AddRange(_inputWidthBounds);
        AntecedentSink?.Invoke(assumptions);
        // What a model is read at: the goals, to name a row, and each input's
        // parts, to name the input.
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

        // Even after the refusal predicate prunes the constructs the encoder
        // cannot model, a pathological formula can drive Z3 into a long search.
        // The bound converts that into the UNKNOWN the switch below maps to
        // Unverified, instead of hanging compilation / CI.
        using var solver = SolverBounds.NewSolver(_ctx, coreFallback: CompareCalleeRejections);
        solver.Assert(_ctx.MkNot(fullGoal));
        var status = solver.Check(evaluations);
        var primaryQuery = status == Status.UNSATISFIABLE && captureVerifiedQuery is not null
            ? solver.ToString()
            : null;

        return status switch
        {
            // The claim holds over ℤ — but `Verified` must also mean
            // defect-free (ADR-0009). Discharge the overflow side-conditions
            // before promising it; a reachable defect downgrades to Refused.
            Status.UNSATISFIABLE => BuildVerifiedResult(
                assumptions, trackedAssumptions, rows, globalObEnd, collectProofEvidence,
                primaryQuery, captureVerifiedQuery, evaluations, Counterexample),
            Status.SATISFIABLE => Counterexample(solver.Model, null),
            // #482 — distinguish a transient resource/time abort (retriable)
            // from the solver genuinely being unable to decide the goal, and
            // carry Z3's own reason string so the two are visible downstream.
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

    /// <summary>Per-row encoding: the goal, the row's assumed preconditions, and
    /// the half-open slice of <see cref="SmtExprEncoder.OverflowObligations"/>
    /// this row's encoding produced. <see cref="BodyRejects"/> is where the
    /// body rejects on a value row, outside the row's domain (#751).</summary>
    private readonly record struct RowEncoding(
        BoolExpr Goal,
        BoolExpr Comparison,
        IReadOnlyList<BoolExpr> Assumptions,
        IReadOnlyList<UnsatCoreAssumption> TrackedAssumptions,
        int Line,
        int Column,
        IReadOnlyList<DefectRegion> Regions,
        BoolExpr? BodyRejects = null);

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
    // the sampler covers their executable side. For each integer
    // `+ - *` (or unary `-`) intermediate, prove MIN ≤ term ≤ MAX under the
    // obligation's runtime width and evaluation condition; a reachable violation
    // (SAT) or an undecidable bound (unknown) refuses with a bound-the-input
    // hint rather than silently passing. A SAT refusal carries Z3's model, and
    // `ProofDischargeEngine` fails the claim once the run meets the defect there.
    private DischargeResult? DischargeDefectFreedom(
        IReadOnlyList<BoolExpr> globalAssumptions,
        IReadOnlyList<RowEncoding> rows,
        int globalObEnd,
        Expr[] evaluations,
        Func<RemoteModel, string?, DischargeResult> counterexample)
    {
        if (_exprEncoder.OverflowObligations.Count == 0) return null;

        // Base antecedent for every scope: the global assumptions plus the
        // runtime-width bounds on the inputs (a parameter is a valid long/int,
        // so reading it back cannot overflow — Z3 needs telling).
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

    // Assume MIN_w ≤ const ≤ MAX_w for an integer input, so the defect-freedom
    // discharge models it as a valid runtime value rather than an unbounded ℤ.
    private void AddInputWidthBound(Expr z3Const, SmtExprEncoder.IntWidth width)
    {
        if (z3Const is not IntExpr intConst) return;
        var (min, max, _) = BoundsFor(SmtExprEncoder.RangeFor(width), real: false);
        _inputWidthBounds.Add(_ctx.MkGe(intConst, min));
        _inputWidthBounds.Add(_ctx.MkLe(intConst, max));
    }

    // Assume an input holds a value its declared type can REPRESENT. A `Date`
    // holds a day number between year 1 and year 9999 (ADR-0029) and a
    // `Decimal` a magnitude under the coefficient bound (#910); no run can
    // build either type outside its range, so the fact restricts the quantified
    // domain on the goal side as well as the defect-freedom side. That is what
    // separates it from the width bound above: an out-of-width `Integer` is a
    // value a run reaches and throws on, and this is a value it never holds.
    //
    // Without it a difference of two dates reads as an overflow no run can
    // reach, a claim true of every `Date` fails on a day number ten thousand
    // years before `DateOnly.MinValue`, and halving a `Decimal` refuses on a
    // magnitude the type cannot hold.
    private void AddRepresentableInputBound(Expr z3Const, TypeRef typeRef)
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

    /// <summary>The terms that hold a <c>Decimal</c> input (<see cref="SmtExprEncoder.DecimalInputs"/>).</summary>
    internal IReadOnlyList<ArithExpr> DecimalInputs => _exprEncoder.DecimalInputs;

    private DischargeResult? CheckOverflowSlice(
        int start, int end, List<BoolExpr> antecedent, IReadOnlyList<GatedCheck> gated,
        Expr[] evaluations, Func<RemoteModel, string?, DischargeResult> counterexample)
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
        var seen = new HashSet<(SmtExprEncoder.RuntimeRange Range, uint TermId, uint GuardId, uint Condition, DefectKind Kind, bool CheckRange)>();
        for (int i = start; i < end; i++)
        {
            var ob = obligations[i];
            var guardId = ob.PathGuard is null ? 0u : ob.PathGuard.Id;
            if (!seen.Add((ob.Range, ob.Term.Id, guardId, ob.Condition?.Id ?? 0, ob.Kind, ob.CheckRange))) continue;
            var (min, max, rangeName) = BoundsFor(ob.Range, ob.Term.IsReal);
            var violation = _ctx.MkNot(_exprEncoder.InRange(ob with { PathGuard = null }));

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
            var s = solver.Check(evaluations);
            solver.Pop();

            if (s == Status.SATISFIABLE)
            {
                // The defect's NAME comes from the one vocabulary (ADR-0009),
                // so a rename reaches every tier that reports a defect rather
                // than leaving this literal printing the old phrase.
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

    /// <summary>
    /// Turn every overflow obligation the claim's ANTECEDENT recorded into an
    /// assumption, and take it off the list.
    /// <para>An input on which the antecedent itself raises a defect is outside
    /// the claim's domain, so the claim says nothing about it and neither tier
    /// answers for it: the sampler leaves the sample out, and here the bound is
    /// ASSUMED rather than proved. Proving it instead refuses a claim over
    /// inputs the claim excludes — `check value * value >= 0.0` cannot state a
    /// domain the tier will not then hold against it.</para>
    /// <para>The rule reaches every obligation the antecedent SHARES with the
    /// body or a row, because a shared term is ONE term: the body re-records
    /// the obligation past this mark, and the assumption discharges it. That is
    /// the rule rather than a leak — an input the antecedent raises on is
    /// outside the domain, so the body is never asked about it. A term the
    /// antecedent does not name, or names under a different path guard, keeps
    /// its obligation.</para>
    /// </summary>
    private void AssumeAntecedentObligations(int mark, List<BoolExpr> assumptions)
    {
        var obligations = _exprEncoder.OverflowObligations;
        for (int i = mark; i < obligations.Count; i++)
        {
            // `InRange` owns the fact, and carries the path guard: a term
            // behind a short-circuit path is only evaluated when that path
            // holds, so the domain excludes only inputs that reach it.
            assumptions.Add(_exprEncoder.InRange(obligations[i]));
        }
        _exprEncoder.DropObligationsSince(mark);
    }

    // The numeral has to share the term's sort: Z3 coerces an Int against a
    // Real, but the Decimal bounds do not fit a `long` and `MkInt` reads a
    // string rather than a number for the same reason. The text comes from
    // `SmtExprEncoder.Numeral`, which owns the rendering for both sorts.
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

    // Build the Failed result from a SAT model: name the disproven assertion
    // row and attach the structured counter-example so WitnessPrettyPrinter
    // renders it on the LSP / CLI surfaces.
    private static DischargeResult BuildFailure(
        RemoteModel model, IReadOnlyList<BoolExpr> goals, ForallBlock proof,
        IReadOnlyList<(string Param, IReadOnlyList<string> Path, Expr Value)> recordFields,
        IReadOnlyList<UnionInput> unionInputs, IReadOnlyList<RecordInput> recordInputs, Func<string, bool> minted,
        string? lead = null)
    {
        var bindings = ExtractBindings(model, minted);
        // A union input reads as the variant whose recogniser the model sets,
        // not as the solver's name for an element of an uninterpreted sort.
        // Where the case carries values the model reads, the binding shows
        // them too (#1241, D8), and the witness holds the case as a variant.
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
        // A record input reads as the fields the claim reads off it, not as
        // the solver's projection functions, which name no input (#1241).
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

    /// <summary>
    /// A union input's case as a counter-example shows it: the case alone,
    /// the case and the one value a type case holds (<c>Integer 3</c>), or
    /// the case and its named values (<c>Card { Number: 3 }</c>). A value the
    /// model gives no readable form for (an element of a sort the solver
    /// cannot show, such as a union with a payload) is left out, so a case
    /// with none left is shown by its name, and its witness is the name.
    /// </summary>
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

    /// <summary>
    /// A record input as a counter-example shows it: its type and the fields
    /// the claim reads off it (<c>Window { A: 1, B: 2 }</c>), a nested record
    /// the same way. Null when the model gives none of them a readable value.
    /// </summary>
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

    /// <summary>A model value as a counter-example shows it, or null when it
    /// names no value. A numeral reads as <see cref="Z3Values.Render"/> writes
    /// it; Z3 writes another negative term as <c>(- x)</c>, and an element of
    /// an uninterpreted sort as <c>Sort!val!0</c>.</summary>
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

    /// <summary>The witness with each union input that shows a case's values
    /// given as that case, and each record input given as its fields.</summary>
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

    /// <summary>A quantified input of a union type, with the recogniser test
    /// of each of its variants, registered with the check so a counter-example
    /// names the variant (#744).</summary>
    private sealed record UnionInput(
        string Name, IReadOnlyList<(string Variant, Expr Test, IReadOnlyList<(string? Field, Expr Value)> Readings)> Recognisers);

    /// <summary>A quantified input that is not a union, with the fields the
    /// claim reads off it; a counter-example shows it by them (#1241).</summary>
    private sealed record RecordInput(string Name, string Type, IReadOnlyList<SmtExprEncoder.FieldRead> Fields);

    /// <summary>Each binding, other than a union input, that the encoding read
    /// a field off.</summary>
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

    /// <summary>
    /// Each binding whose type is a union this tier has the
    /// effective variants of. Such an input is one of its variants and not two
    /// of them, the facts a matched subject carries, so they are asserted for
    /// every union input rather than only for a matched one.
    /// </summary>
    private List<UnionInput> UnionInputs(ForallBlock proof, Environment env)
    {
        var inputs = new List<UnionInput>();
        var names = proof.Bindings.Select(
            binding => (binding.Name, Type: ForallBindingTypes.Resolved(binding, _analysis.Typed)));
        foreach (var (name, type) in names)
        {
            if (type is null || !env.TryGet(name, out var term)) continue;
            var union = _analysis.BaseTypeName(type);
            if (_analysis.EffectiveVariantsOf(union) is not { Count: > 0 } variants) continue;
            _exprEncoder.AssertVariantDomain(term, union, variants);
            // The readings are shown, not claimed: whatever obligations their
            // encoding records belong to no row.
            var mark = _exprEncoder.OverflowObligations.Count;
            inputs.Add(new UnionInput(name, variants
                .Select(v => (v.Name, (Expr)_ctx.MkApp(_exprEncoder.RecogniserFor(term, union, v.Name), term),
                    _exprEncoder.CaseReadings(term, union, v)))
                .ToList()));
            _exprEncoder.DropObligationsSince(mark);
        }
        return inputs;
    }

    /// <summary>
    /// The field projections of every shape or entity binding, nested
    /// shapes included, when <see cref="ResolveRecordWitnesses"/> is set. Each
    /// is registered with the check so the model gives its value. A field the
    /// encoder cannot read is left out, and the witness then lacks it.
    /// </summary>
    private List<(string Param, IReadOnlyList<string> Path, Expr Value)> EncodeRecordFields(
        ForallBlock proof, Environment env)
    {
        var fields = new List<(string Param, IReadOnlyList<string> Path, Expr Value)>();
        if (!ResolveRecordWitnesses) return fields;
        // The projections are read, not claimed: whatever obligations their
        // encoding records belong to no row.
        var mark = _exprEncoder.OverflowObligations.Count;
        foreach (var binding in proof.Bindings)
        {
            if (ForallBindingTypes.Resolved(binding, _analysis.Typed) is not { } type) continue;
            CollectRecordFields(
                binding.Name,
                new IdentifierExpr(binding.Name, binding.Location),
                type.Name,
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
        // Three levels reach every record the repository nests; a deeper
        // (or recursive) one leaves its witness without a row.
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

    /// <summary>The witness with each record parameter given as its fields' values.</summary>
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

    // The failing row is the first goal the model falsifies. Each goal is a
    // row's `precondition => comparison`, so a row whose own precondition the
    // model violates evaluates true (vacuous) and is correctly skipped — the
    // reported row is one whose comparison actually fails.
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

    // Encode each check condition against the given environment and append it
    // to the assumption set. A check that fails to encode as Boolean surfaces
    // as the usual EncoderUnknownException, which the discharge caller maps to
    // Unverified — the refusal predicate already screens out the non-exact and
    // out-of-module constructs a precondition might contain.
    // <paramref name="guard"/> is the condition under which the checked code is
    // reached. A `check` says what holds when the callee returns, so on a
    // guarded path the fact is `guard ⇒ check` and nothing stronger (#979).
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
            // Floor = obligation count AFTER this condition's arithmetic, so the
            // check guards everything encoded later (later checks, the body) but
            // not its own condition.
            floors?.Add(_exprEncoder.OverflowObligations.Count);
            // A copy: the callee body binds its locals into the same frame.
            sources?.Add((check, env.Fork()));
            if (sources is not null) _calleeCheckOwners.Add(owner ?? "");
        }
    }

    // For every forall binding whose declared type is a refined
    // alias, assert the alias chain's inherited `check` clauses (each expressed
    // against a `value` binding) against that binding's Z3 const. #458(b).
    // The chain is the BOUND one (ModuleAnalysis.AliasChecksOf, #1276): an
    // imported alias's base is the alias its own module names, never one this
    // module declares under the same name, so the proof assumes exactly what
    // the reachability domain assumes.
    // A record's checks hold of it too (#751): no path builds one its checks
    // refuse, so they are domain axioms of the binding.
    private void AssumeBindingAliasChecks(
        ForallBlock proof, Environment env, List<BoolExpr> assumptions,
        List<UnsatCoreAssumption> tracked)
    {
        // Each type is bound where it is written, so its checks are those of
        // the declarations it names (Codex P2 on #1286).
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
            var type = ForallBindingTypes.Resolved(binding, _analysis.Typed);
            AssumeFor(binding.Name, type is null ? null : _analysis.BindType(type));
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
        // Defensive: semantic analysis rejects a parameter type that does not
        // resolve (TRULIC2001) before any claim reaches the encoder, so no test
        // reaches this branch. If it is ever reached, a strict caller (outcome
        // credit) must fail the row rather than credit it, and a tolerant
        // caller (proof discharge) only loses an antecedent.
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

    private List<RowSlot> ParameterInputsOf(VerifyAssertion assertion)
    {
        var paramCount = Function.Params.Count;
        var rowInputs = _analysis.Typed.RowSlotsOf(assertion).ToList();
        if (rowInputs.Any(slot => slot.Kind == RowSlotKind.Capability))
        {
            throw new EncoderRefusalException(
                "capability-bearing verify rows are not encoded",
                VerificationFailureReason.RefusedOperator);
        }
        var typedInputs = rowInputs
            .Where(slot => slot.Kind == RowSlotKind.Parameter)
            .ToList();
        var parameterInputs = assertion.Inputs.Count == paramCount
            && (TransitionClaimFunctions.IsHidden(Function) || typedInputs.Count == 0)
                ? assertion.Inputs.Select((input, index) => new RowSlot(
                    input, Function.Params[index].Type, null,
                    Function.Params[index].Name, RowSlotKind.Parameter)).ToList()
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
        // The implicit LHS is `EnclosingFunction(tuple)`. We inline the
        // function's body with each parameter substituted by the
        // corresponding tuple expression.
        var parameterInputs = ParameterInputsOf(assertion);

        var regions = new List<DefectRegion>();
        var empty = System.Array.Empty<BoolExpr>();
        var emptyGated = System.Array.Empty<GatedCheck>();

        var calleeMark = _calleeCheckAssumptions.Count;
        var landingPreconditions = new List<BoolExpr>();
        var trackedLandingPreconditions = new List<UnsatCoreAssumption>();

        // Tuple inputs are the arguments — evaluated before any check, so their
        // arithmetic is checked under the global antecedent only. Encoded in the
        // proof's `env` (bare `n` resolves to its forall const); the body is then
        // inlined in a FRESH environment of only the function's own parameters
        // (lexical scoping).
        var callEnv = new Environment();
        foreach (var parameterInput in parameterInputs)
        {
            var parameter = Function.Params.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, parameterInput.Name, StringComparison.Ordinal))
                ?? throw new EncoderUnknownException($"row input names no parameter `{parameterInput.Name}`");
            var inputStart = _exprEncoder.OverflowObligations.Count;
            var inputSlot = _analysis.BaseTypeName(parameter.Type);
            var inputExpr = Encode(parameterInput.Input, env, inputSlot);
            // The body computes with the parameter as its DECLARED type, so seed
            // that width onto the bound argument (ADR-0009): a literal row input
            // carries no width of its own.
            // The SLOT owns the host range, and a row may write any expression
            // into it. Analysis reports TRULIC2115 when the value cannot fill
            // the slot, and emitted rows retain Roslyn's check. The encoder
            // repeats the rule for direct and below-analysis consumers so the
            // body never computes with the binding's incompatible host range
            // (ADR-0029).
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
        // #499 — the enclosing function's `check … rejects` preconditions are
        // assumed as the row's antecedent for THIS row's inputs (encoded in
        // callEnv). But each check's OWN arithmetic is evaluated at runtime, so
        // its overflow obligations are checked under the EARLIER checks only —
        // not under itself (an unsatisfiable check would vacuously excuse the
        // overflow the runtime throws on) and not under later checks. The
        // refusal predicate already screened these conditions.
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

        // The body runs only when every check passed, so its arithmetic is
        // checked under all the function's checks. Inlined callees' preconditions
        // are assumed too — a callee body only runs for arguments its own checks
        // admit — but as GATED assumptions: each guards only the obligations at or
        // past its floor (the callee body), never its own condition's arithmetic,
        // so a callee `check` cannot vacuously excuse an overflow in the check
        // itself (the R2 guard, one level down).
        var passedRowChecks = new List<BoolExpr>(rowPreconditions);
        var bodyStart = _exprEncoder.OverflowObligations.Count;
        // A rejecting function's body may leave as a rejection (#751): its
        // `reject` statements and the landings its clause carries are arms.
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
            var patternArms = new List<(BoolExpr When, string? Kind)>();
            _rejectionArms = patternArms;
            _inRowPattern = true;
            try
            {
                patternComparison = EncodePattern(items, lhsValue, env);
            }
            finally
            {
                _rejectionArms = null;
                _inRowPattern = false;
            }
            arms.AddRange(patternArms);
            var patternGated = new List<GatedCheck>();
            for (int i = bodyCalleeEnd; i < _calleeCheckAssumptions.Count; i++)
                patternGated.Add(new GatedCheck(_calleeCheckFloors[i], _calleeCheckAssumptions[i]));
            // The subject already passed its checks. A call in the pattern
            // can only assume its own check after it evaluates the condition.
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

        // Fold this row's callee preconditions into the row GOAL (not the defect
        // antecedents) and drop them — and their parallel floors — from the
        // global lists so they don't leak into a sibling row or the where clause.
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
        // An input on which the body rejects leaves the claim's domain, as an
        // input a `check` rejects does (§6.9.2): the row speaks of the inputs
        // the function returns a value for (#751).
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

    /// <summary>
    /// A <c>rejects</c> row (#751): the call rejects, and the FIRST rejection
    /// it meets, in the order the code runs, is the row's kind. The function's
    /// own checks run first, each rejecting where it fails and every check
    /// before it passed; the body's arms follow, reached only when every check
    /// passed. A row whose kind the clause does not carry stays out of the tier.
    /// Inlined callees' checks remain the row's antecedent, as for a value row.
    /// </summary>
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
        // An arm carries the kind a body rejects with, not its payload, so a
        // row that states one (`rejects E.Bad { Code: 999 }`) would pass on
        // any payload of that kind.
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

    /// <summary>
    /// An <c>is { … }</c> row over the function's result (#744): each
    /// <c>Path: value</c> item compares the field the path reads with the
    /// value by the field's declared equality, and each predicate item reads
    /// the result's fields by their bare names, as the row's emitted check
    /// does. The row holds when every item does.
    /// </summary>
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

    /// <summary>
    /// Compares two calls by the member and payload of their first inlined
    /// rejection, or by their values when neither rejects. Checks for one
    /// member form one outcome across every callee and call site. The
    /// function's checks guard the goal, and the candidate's checks must pass.
    /// Different check sequences or dependent payload encodings refuse it.
    /// </summary>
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

        // The left side is the function itself, whose own checks are the
        // antecedent; the right side calls the candidate, so its own checks
        // come first in its list. They are a whole prefix: a check condition
        // cannot call a function that can reject (TRULIC2141), and a function
        // that calls a checked one must declare that it rejects (TRULIC2027),
        // so no callee check is inlined among them. The calls the two bodies make pair up
        // after them, by source position, and any other shape is refused.
        var own = rightChecks.Count - leftChecks.Count;
        if (own < 0
            || leftSources.Zip(rightSources.Skip(own)).Any(p => p.First.Clause.Location != p.Second.Clause.Location))
        {
            throw new EncoderUnknownException(
                "the two sides inline different callee checks, so their rejections cannot be compared");
        }

        var comparison = BuildComparison(lhsValue, rhsValue, assertion.Expected.ComparisonOp);
        // Where the function's own checks admit the input, the original runs
        // its body, so the candidate must pass its own checks too.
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
        // A member is one outcome across all checks: each side fails first in
        // its group exactly when the other does, and then the payloads of the
        // two first failures agree field by field.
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
        // Range safety follows from the fault comparison on these inputs;
        // precision obligations still require the existing exactness check.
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

    /// <summary>
    /// Resolves <paramref name="check"/> to its member identity and payload.
    /// An unresolved rejection keeps a position key and compares only with itself.
    /// </summary>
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

    /// <summary>
    /// That the payload of the left side's first failing check in one member's
    /// group equals the right side's, by the declared equality of each field
    /// of <paramref name="kind"/>. Each payload is encoded once, and each side
    /// selects its first failure's payload, so the size is linear in the
    /// group. An Integer field value beside a Rational one is widened, which
    /// is exact and is how the run compares the two. Encoding must not add an
    /// obligation or a callee check. Null when the member has no payload.
    /// </summary>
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

    /// <summary>The value of field <paramref name="field"/> in the payload of
    /// the first failing check of a group: the failures exclude each other, so
    /// a chain of <c>ite</c> picks it.</summary>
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

    // A parameter SLOT owns its type, and the caller may write any expression
    // into it. A `verify` row is emitted, so Roslyn rejects a row that fills a
    // `long` slot with a `DateTimeOffset`. A `verify … forall` row, a `where` clause and
    // a call inside either are never emitted, and the analyzer does not
    // type-check them. So the encoder states the rule for every slot it binds
    // (ADR-0029).
    //
    // The test is the NAME, because the consumers read the name.
    // `ClassifyTemporalArithmetic` denotes a value on a scale for `Instant`
    // and `Duration` only. A `LocalDateTime` written into an `Instant` slot kept its
    // own name and found no scale row, so the obligation fell back to `Integer`
    // and an overflowing shift reported `Verified`. The two RANGES are equal,
    // so a rule keyed on the range passed it.
    //
    // Two ways to fail. The written value names a DIFFERENT timeline type. Or
    // it carries no name the encoder can read, and a timeline slot takes a
    // value it can read as that type — no timeline literal encodes, so an
    // untyped input is a plain integer term.
    //
    // Refusing, rather than seeding the slot's type onto the term. `SeedBaseType`
    // keys on the hash-consed term, so seeding here would retype that term
    // everywhere else it appears, and a correct sibling row would then refuse
    // with a reason that is false of it.
    // So every value written into a timeline slot has to arrive already carrying
    // its name. A time literal does: `SmtExprEncoder.EncodeStringLiteral` gives
    // its count a constant named for the (type, count) pair, which can carry a
    // tag where the hash-consed numeral could not. A term with no name at all is
    // one this encoder cannot place on a timeline, and it refuses.
    // `AWrittenTypeThatIsNotTheSlots_StillRefuses` holds that line.
    private void RefuseSlotMismatch(Expr written, ParamDecl slot, string what, AstNode? source = null) =>
        RefuseSlotMismatch(written, slot.Type, $"parameter `{slot.Name}`", what, source);

    private void RefuseSlotMismatch(
        Expr written, TypeRef slotType, string slotDescription, string what, AstNode? source = null)
    {
        var slotBase = _analysis.BaseTypeName(slotType);
        var slotIsTimeline = SmtTypeMapping.IsTimelineName(slotBase);
        var writtenBase = source is null ? _exprEncoder.BaseTypeOf(written)
            : TableBaseOf(_analysis)(source) ?? _exprEncoder.BaseTypeOf(written);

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
        // Row expectations compare through the same declared-equality expansion
        // as an in-body `==` (#367), so a forall row asserting an entity result
        // means identity equality, not sameness of an opaque sort element.
        // The row's left side is the enclosing function's result, so its
        // declared type is known here and never has to be guessed from a sort.
        var rowType = _analysis.BaseTypeName(Function.ReturnType);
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
        // A claim's comparison gives the same monotone facts an in-body one
        // does (R2.11): `t ≤ s ⇒ rnd(t) ≤ s` for a value `s` the host keeps.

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
            // The same sentence an unresolvable callee gets: one construct, one
            // answer, and the refusal census reads the callee's name off it.
            throw new EncoderUnknownException(
                $"call to `{fn.Name}` is not encoded by the SMT expression encoder: it has no "
                + "body to inline");
        }
        // Every body, the proved function's and each inlined callee's, reads
        // its rejections against ITS OWN clause (#751). A callee with no
        // clause gets an empty frame: its landings throw at run time, so they
        // are no rejection of the caller and add no arm.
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

    /// <summary>
    /// Refuses the claim when <paramref name="fn"/>, a body the encoder
    /// inlined, lands a value whose rejection its clause carries where the
    /// tier did not encode it: in one of its <c>check</c>s. Every other
    /// position reaches <see cref="RecordLandingRejections"/> through the
    /// expression encoder. Such a landing rejects at run time, and the tier
    /// would read it as an identity.
    /// </summary>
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

    /// <summary>
    /// The identity of the kind a written rejection names, read against the
    /// clause of the innermost body (#751): a bare name when exactly one carried
    /// kind has it, a qualified one when its owner is a carried owner.
    /// </summary>
    private string? KindIdentity(AstNode written)
    {
        if (_channelFrames.Count == 0 || RejectionForms.Resolve(written) is not { } form)
            return null;
        var (channels, scope) = _channelFrames[^1];
        return KindIn(channels, form, scope)?.Identity;
    }

    /// <summary>The kind <paramref name="form"/> names among
    /// <paramref name="channels"/>, as <see cref="KindIdentity"/> reads it: the
    /// judgment of a written head (<see cref="RejectionHeads"/>) in the scope
    /// of the module that writes it, so a qualified owner is its qualifier and
    /// type as one pair, never its last segment.</summary>
    private static RejectionKind? KindIn(ChannelSet channels, RejectionForm form, RejectionScope scope) =>
        RejectionHeads.Judge(form, channels, scope) is { Verdict: HeadVerdict.Resolved, Kind: { } kind }
            ? kind
            : null;

    /// <summary>The rejection scope of the module that declares
    /// <paramref name="function"/>: the proved function's own module, or the
    /// module of a callee it inlines.</summary>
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

    /// <summary>
    /// The rejections a landing of <paramref name="value"/> (encoded as
    /// <paramref name="encoded"/>) adds (#751): for each alias the node lands
    /// at, and the record it builds, each check whose rejection the innermost clause carries rejects
    /// where it fails and every check before it passed. A check the clause does
    /// not carry throws, which a row does not model; it adds nothing. The
    /// expression encoder calls it for every node it encodes, so a `let`, a
    /// return, an argument and a `with` field are read the same way. In a
    /// row's <c>is { … }</c>, outside every body, each check of a record the
    /// predicate builds rejects the row (<see cref="_inRowPattern"/>).
    /// </summary>
    private void RecordLandingRejections(AstNode value, Expr encoded)
    {
        if (_rejectionArms is null)
            return;
        var inRow = _channelFrames.Count == 0;
        if (inRow && !_inRowPattern)
            return;
        var guard = _exprEncoder.CurrentPathGuard();
        foreach (var (type, declaring) in LandingSites.TypesAt(value, _analysis))
        {
            var accepted = inRow
                ? null
                : RejectionChannels.AcceptedAt(_channelFrames[^1].Channels, type, declaring, _analysis);
            if (inRow ? !type.IsRecord : accepted!.Count == 0)
                continue;
            _modelledLandings.Add(value);
            // An alias's check reads `value`; a record's reads its fields, each
            // the field of the record the landing builds.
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
                BoolExpr holds;
                try
                {
                    holds = Encode(check.Condition, checkEnv) as BoolExpr
                        ?? throw new EncoderUnknownException("a check at a landing did not encode as Boolean");
                }
                catch (EncoderUnknownException ex) when (inRow && ex is not EncoderResourceException)
                {
                    throw new EncoderRefusalException(
                        $"the `{type.Name}` an `is {{ … }}` row builds at line {value.Location.Line}, column "
                        + $"{value.Location.Column} runs a check the SMT tier does not encode: {ex.Message}",
                        (ex as EncoderRefusalException)?.Reason ?? VerificationFailureReason.RefusedOperator);
                }
                var kind = AliasRejectionKinds.KindOf(check, declaring.Name, type, scope);
                var carried = kind is null || accepted is null ? null : accepted.FirstOrDefault(k => k.SameAs(kind));
                if (inRow || carried is not null)
                {
                    var fails = _ctx.MkAnd(passed, _ctx.MkNot(holds));
                    _rejectionArms.Add((guard is null ? fails : _ctx.MkAnd(guard, fails), carried?.Identity));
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
                    // A `let` names its own slot when it is annotated, the same
                    // way a parameter does.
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
                    // A returning guard's false branch is the rest of this
                    // block. This is the value-producing form of
                    // `if (c) { return a; } return b;`.
                    // Condition first (outside the branch guards), so its own
                    // arithmetic is not guarded by itself.
                    var cond = _exprEncoder.EncodeCondition(ifs.Condition, localEnv.Table);
                    if (cond is not BoolExpr bcond)
                    {
                        throw new EncoderUnknownException("if condition is not Boolean");
                    }
                    // Guard each branch's overflow obligations by its reachability
                    // condition so an unreachable branch's arithmetic can't refuse a
                    // real proof (ADR-0009); mirrors EncodeIfExpr.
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

                    // A branch that rejects has no value: the other branch's
                    // value stands for the statement, and the rejection arm the
                    // branch recorded says when it is never read (#751).
                    if (thenE is null || elseE is null)
                        return thenE ?? elseE;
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
            Block block => EncodeBlock(block, env)
                ?? throw new EncoderUnknownException("the expression block rejects on every path"),
            _ => throw new EncoderUnknownException(
                $"expression form `{node.GetType().Name}` is not encoded"),
        };
    }

    /// <summary>
    /// The collection and string members, under the sequence sort a `List`
    /// encodes to (#729, ADR-0028).
    /// <para>
    /// Two outcomes, and the difference is the point. `take` and `drop`
    /// DISCHARGE, as the value `Length` does on the projection path: Z3's
    /// sequence theory carries length and slicing, and SMT-LIB's
    /// `seq.extract` clamps exactly as Trulic documents these members to. Everything else REFUSES — a refusal is warning-level and leaves the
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
            case "sort" when arguments.Count == 2:
                throw new EncoderRefusalException(
                    "`sort` with linguistic collation is refused: the host supplies the collation table, and the proof tier has no pinned table to encode",
                    VerificationFailureReason.RefusedOperator);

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
            // No difference of two of them leaves the `Integer` range.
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
                throw new EncoderRefusalException($"`{refusing}` is refused: {reason}", VerificationFailureReason.RefusedOperator);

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
            + "sequence theory this member is discharged under does not apply",
            VerificationFailureReason.RefusedOperator);

    private IntExpr AsInteger(AstNode argument, Environment env, string member) =>
        Encode(argument, env) as IntExpr
        ?? throw new EncoderRefusalException(
            $"`{member}` is refused: its count does not encode as an integer",
            VerificationFailureReason.RefusedOperator);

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

        // An explicit alias call `WireId(i)` is the value of its argument; the
        // landing it makes is read off the encoded node (#751).
        // In a check another module declares, the call is an alias call only
        // where that module's own scope names the same alias (Codex P2 on #1286).
        var foreign = _analysis.ForeignCheckOwner(call);
        if (call.Arguments.Count == 1 && _analysis.AliasCall(call.Target) is { } aliasPlan
            && (foreign is null || _analysis.NamesAliasIn(call.Target, aliasPlan.AliasType, foreign)))
            return Encode(call.Arguments[0], env, _analysis.BaseTypeName(aliasPlan.AliasType.Type));

        // A check another module declares (an imported alias's or record's)
        // calls a function of its own module, and a function of this module
        // spelled alike is another function (Codex P1 on #1286): the call is
        // read as no function of this module answers it.
        if (_functionsByName.ContainsKey(name) && foreign is not null)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` is not encoded by the SMT expression encoder: a check of another module "
                + $"makes it, and this module's `{name}` is not that function");
        }

        if (!_functionsByName.TryGetValue(name, out var callee))
        {
            // The shared substrate's own sentence for an unencodable call. One
            // construct says one thing on both tiers, and the refusal census
            // reads the callee's name off it to tell a collection gap from a
            // string one (#897).
            //
            // The reason says what this encoder KNOWS — no function of this
            // module answers the name — and not why. An imported function and a
            // collection intrinsic both arrive here as a bare call after the
            // UFCS rewrite, so naming an import would be a claim about the one
            // the encoder cannot separate from the other.
            throw new EncoderUnknownException(
                $"call to `{name}` is not encoded by the SMT expression encoder: no function of "
                + "this module answers that name");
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
            var argSlot = _analysis.BaseTypeName(callee.Params[i].Type);
            var argExpr = Encode(call.Arguments[i], env, argSlot);
            RefuseSlotMismatch(argExpr, callee.Params[i], $"argument {i + 1} to `{callee.Name}`", call.Arguments[i]);
            // The callee body computes with its parameter as the DECLARED type;
            // seed that width so inlined arithmetic is checked at the callee's
            // width, not the caller argument's (ADR-0009).
            BindIntoSlot(argExpr, callee.Params[i].Type, callee.Params[i].Name);
            callEnv.Bind(callee.Params[i].Name, argExpr);
        }

        // #499 — the callee only returns for arguments satisfying its own
        // `check` preconditions, so any use of its inlined value carries those
        // as facts (bound to the argument expressions via callEnv). #979 — the
        // fact is about the path that REACHES the call, so it is assumed under
        // the current guard (§6.9.2 states the rule and the guard table). A
        // call under no branch has a null guard and assumes the check itself.
        //
        // The module-VC tier has no antecedent to fold them into, so it records
        // them as domain axioms instead — the seam its discharges already drain
        // (#500). `ForModuleVc` states why assuming them is sound there.
        if (_function is null)
        {
            // A LOCAL, not a field: a check condition may itself hold a call, so
            // this method re-enters while the list is being filled.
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
        // term, so re-tagging here would retype the term everywhere else it
        // appears, exactly as the caution on `RefuseSlotMismatch` says.
        // Inlining is a finite unfolding, so a callee whose BODY is already being
        // inlined has no fixed point this tier can build. Trulic bans recursion
        // (#278), so this fires only on source the analyzer should have refused
        // first — and an unguarded inliner would not terminate on it, which is a
        // crash rather than a verdict.
        //
        // NO DEPTH OR BREADTH BOUND, and the reason is the language. TRULIC2038
        // refuses every cycle, so a call graph is finite and acyclic and the
        // unfolding always terminates. Its SIZE is bounded only by the graph,
        // so a deep fan-out unfolds once per path — which is the proof tier's
        // long-standing shape, now also the module-VC tier's.
        //
        // The guard covers the BODY alone. Arguments are evaluated in the
        // caller's frame before the call, so `Double(Double(n))` is two finite
        // unfoldings and not a cycle; guarding them too refused it.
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

    /// <summary>
    /// Tags an input with the name of its type's base, which every read off
    /// the input looks up in this module. A base of another module that this
    /// module's name gives to a declaration that does not read alike would
    /// read that declaration's fields, equality or variants, so the input
    /// refuses (<see cref="ModuleAnalysis.InputReadRefusal"/>, #1276, B9).
    /// </summary>
    private void SeedInputBaseType(Expr z3Const, TypeRef type)
    {
        if (_analysis.BindType(type) is { } bound && _analysis.InputReadRefusal(bound) is { } reason)
            throw new EncoderUnknownException(reason);
        _exprEncoder.SeedBaseType(z3Const, _analysis.BaseTypeName(type));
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
        var baseName = _analysis.BaseTypeName(typeRef);
        return SmtTypeMapping.SortFor(_ctx, baseName);
    }

    /// <summary>
    /// The one seam where a term enters a declared slot (#838): refuse when the
    /// term cannot carry the slot's obligations, then seed the slot's runtime
    /// width so the arithmetic reading it is checked at that width (ADR-0009).
    /// The width resolves through the alias chain, so <c>type Count: Integer</c>
    /// carries the <c>Integer</c> bound. Returns it for the callers that also bound the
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
        var baseName = _analysis.BaseTypeName(slotType);
        if (!SlotObligation.CanCarry(written, baseName))
        {
            // States what the encoder knows — that it cannot record the
            // obligation — never a claim about the value, which it cannot type.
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

    // Cap the rendered bindings so a wide counter-example doesn't flood the
    // diagnostic, but make the truncation visible: a silently-dropped binding
    // can be exactly the witness the author needs to reproduce the failure
    // (#424), so the omitted count is appended rather than vanishing.
    private const int MaxModelBindings = 8;

    // Pull the model's witnesses into an ordered (name, value) list, cleaned of
    // Z3-render noise. Sorted by name (Ordinal) so the counter-example renders
    // identically across runs and processes — the same determinism contract
    // WitnessPrettyPrinter holds for the structured witness.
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

    // A symbol the encoder minted for its own bookkeeping. It is a model
    // constant like any witness, so nothing but the name separates the two, and
    // left in, it spends the MaxModelBindings cap ahead of every input that
    // Ordinal order sorts after it. A `Failed` verdict promises the input that
    // breaks the rule, and only the inputs can keep that promise. The claim is
    // EncoderTypeContextTests.ACounterExampleOverManyLiterals_NamesEveryInputAndNothingElse.
    private static bool IsEncoderInternal(string name) =>
        name.StartsWith(SmtExprEncoder.TimeLiteralPrefix, StringComparison.Ordinal);

    // Z3's own value for a division by zero, which a model of a variable
    // divisor carries as a function. The run never divides by zero (the
    // divisor obligation holds), so it names no input. The claim is
    // RoundingTieGridTests.AVariableDivisorCounterexample_NamesOnlyTheInputs.
    private static bool IsSolverDivisionByZero(SmtModelBinding binding) =>
        binding.IsFunction && binding.Name is "/0" or "div0" or "mod0" or "rem0";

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

    /// <summary>Disposes the context this encoder created. A module-VC encoder
    /// borrows the generator's context and closes nothing.</summary>
    public void Dispose()
    {
        if (_ownsContext) _ctx.Dispose();
    }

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
/// the proof path catches it explicitly to report <c>Refused</c> with the
/// carried reason instead of an encoder error.
/// <para>
/// The <see cref="Reason"/> is REQUIRED, and that is the point (#897). Every
/// refusal used to arrive as <c>EqualityInexpressible</c> because the reason
/// was read off the exception TYPE, so a civil-conversion refusal — no <c>==</c>
/// anywhere in it — was counted as demand for a datatype encoding. A site that
/// declines must now say what it declined, and the compiler is what asks.
/// </para>
/// </summary>
internal class EncoderRefusalException : EncoderUnknownException
{
    public EncoderRefusalException(string message, VerificationFailureReason reason)
        : base(message) => Reason = reason;

    /// <summary>The reason a discharge reports for this refusal.</summary>
    public VerificationFailureReason Reason { get; }
}

/// <summary>
/// An ORDERING this tier cannot state (#908). Separate from its base so the
/// refusal carries <c>RefusedOperator</c> — a widenable can't-yet — rather than
/// <c>EqualityInexpressible</c>, which
/// <c>docs/spec/verification-result.CHANGELOG.md</c> writes for an equality
/// position. Discriminating by exception TYPE leaves every sibling refusal on
/// the reason it already had: <c>LocalDateTime</c> arithmetic, and every OPERAND the
/// encoder cannot state, which refuses before any operator is read.
/// </summary>
internal sealed class EncoderOrderingRefusalException : EncoderRefusalException
{
    public EncoderOrderingRefusalException(string message)
        : base(message, VerificationFailureReason.RefusedOperator) { }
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

internal sealed class EncoderResourceException(string message)
    : EncoderRefusalException(message, VerificationFailureReason.OperationalResourceFailure);
