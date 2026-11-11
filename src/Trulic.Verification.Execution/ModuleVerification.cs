using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// Whole-module VC claim families (ADR-0003). Attached to every
/// <see cref="VerificationResult"/> produced by symbolic module analysis,
/// and left <see cref="None"/> on verify rows.
/// </summary>
public enum ModuleVcClaim
{
    None,
    RejectionCompleteness,
    InvariantPreservation,
    CheckSatisfiability,
    MatchExhaustivenessUnderGuards,

    /// <summary>
    /// Decision-table coverage (#394): the disjunction of a table's row
    /// predicates covers the whole input domain. Discharged by SAT-checking the
    /// negated disjunction over numeric / String-literal / Boolean columns
    /// (Integer bases → Int, Decimal bases → Real, String → literal-id hybrid,
    /// Boolean → Bool) — UNSAT is total (Verified); a bounded interior gap is a
    /// coverage hole (Failed, with the model as witness); an open (unbounded)
    /// tail is the wildcard-required case (Refused, deferring to the TRULIC2014
    /// warning). A purely-Boolean table's coverage is discharged here only on
    /// roots the syntactic exhaustiveness tier doesn't run (alias-check /
    /// transition); elsewhere that tier owns it. A column of an unencodable sort
    /// (union, enum, date, …) makes the table Refuse — UNLESS a row's patterns
    /// are all wildcards, which makes coverage trivially total, so no coverage VC
    /// is emitted at all (a row after such a catch-all is instead reported
    /// unreachable; pinned by
    /// <c>UnencodableTableWithWildcardCatchAll_IsTriviallyTotal_NoRefusal</c>).
    /// </summary>
    DecisionTableCoverage,

    /// <summary>
    /// Decision-table per-row reachability (#394): under first-match
    /// semantics a row must match at least one input no earlier row already
    /// claims (<c>rowᵢ ∧ ¬(⋁ rows&lt;ᵢ)</c> SAT). A fully-shadowed row is dead
    /// code (Failed). One VC per row — including row 0, which under a refined
    /// column can be dead over the refined domain with no earlier row to
    /// shadow it.
    /// </summary>
    DecisionTableReachability,

    /// <summary>
    /// Guarded-arrow reachability (#744): under first match each arrow of a
    /// transition's guarded chain is taken for some input
    /// (<c>gᵢ ∧ ¬(g₁ ∨ … ∨ gᵢ₋₁)</c> SAT). A fully shadowed arrow is
    /// <c>Failed</c> (<see cref="VerificationFailureReason.TransitionArrowUnreachable"/>).
    /// </summary>
    TransitionArrowReachability,

    /// <summary>
    /// Guarded-chain fallthrough (#744): the inputs a chain closed by
    /// <c>otherwise rejects</c> leaves to it, reported with a witness on a
    /// <c>Verified</c> row. An <c>otherwise</c> no input reaches is
    /// <c>Failed</c>.
    /// </summary>
    TransitionFallthrough,

    /// <summary>
    /// Alias landing (#751): a value that enters an alias slot, where a
    /// failing check would throw because the code neither carries nor handles
    /// it, passes the alias's checks. Z3 proves the checks from the facts the
    /// landing may assume (<c>Verified</c>); a model is a counterexample
    /// (<c>Failed</c>), and a landing whose value or needed facts the tier
    /// does not read is <c>Refused</c>. Every non-<c>Verified</c> row reports
    /// the locked error <c>TRULIC3020</c>.
    /// </summary>
    AliasLanding,

    /// <summary>Whether an outcome has a legal reaching input; operational loss provides no evidence.</summary>
    OutcomeReachability,
}

/// <summary>
/// Per-VC tier classification (ADR-0003). Metadata for #276's scheduler;
/// the runtime does not change behavior based on tier.
/// </summary>
public enum VcTier
{
    /// <summary>Closes without invoking Z3 (e.g. structural short-circuit on invariant preservation).</summary>
    Instant,

    /// <summary>Linear arithmetic / booleans / datatypes; closes in solver time on the order of milliseconds.</summary>
    Fast,

    /// <summary>Nonlinear arithmetic, sequence theory, or anything Z3 may take seconds on.</summary>
    Background,
}

/// <summary>
/// Why a non-<c>Verified</c> outcome occurred. Set on every result whose
/// state is not <see cref="VerificationState.Verified"/>; null otherwise.
/// </summary>
public enum VerificationFailureReason
{
    RejectionVariantDead,

    /// <summary>
    /// Rejection-completeness discharged symbolically (ADR-0010) but the solver
    /// could not decide whether the variant's guard is satisfiable — the VC is
    /// <c>Refused</c> carrying this reason rather than falsely Verified or Failed.
    /// </summary>
    RejectionProducibilityUnknown,

    InvariantViolated,
    TypeUninhabited,
    MatchInputUncovered,
    ProofDisproven,
    TimeoutInDischarge,

    /// <summary>
    /// Z3 returned <c>unknown</c> for a reason other than a resource / time
    /// bound — the solver genuinely could not decide the goal (nonlinear
    /// arithmetic, quantifier reasoning outside its complete fragment, an
    /// incomplete tactic). Distinct from <see cref="TimeoutInDischarge"/>,
    /// which is a transient, load-dependent abort a retry may clear: an
    /// incomplete result is a stable property of the goal, not the machine.
    /// </summary>
    SolverIncomplete,

    /// <summary>
    /// The obligation reaches a construct this tier cannot state, so the
    /// outcome is <c>Refused</c> carrying this reason. Covers unsupported numeric encoding or evidence,
    /// a construct the translator has no case for,
    /// and an ORDERING the tier cannot state — over a sort it cannot order (a
    /// <c>String</c>, a <c>LocalDateTime</c>, a shape, an entity, a list or a map),
    /// over a pair with no common sort, or over two timeline names that
    /// disagree (#908).
    /// <para>
    /// The family is NOT uniformly widenable, and reading it as such is the
    /// mistake #897 found in <see cref="EqualityInexpressible"/>. Most of what
    /// it carries is a "can't-yet" — the claim may be true and the encoder is
    /// what is narrow. Some of it is permanent by a language decision: reading a
    /// civil component off a temporal value is not linear integer arithmetic
    /// (ADR-0029). Numeric encoding must preserve typed bounds, exact
    /// representation checks and Rational evidence admission (ADR-0044).
    /// </para>
    /// <para>
    /// Which is which is not read off this member. The dogfooded
    /// <c>RefusalOwnershipOf</c> in
    /// <c>src/Trulic.Verification/SmtEncodingPolicy.trulic</c> classifies each
    /// refusal CAUSE as encoder-owned or language-intended, and the refusal
    /// census ranks demand by that. This member says what the tier could not
    /// state; that policy says whether stating it is work worth doing.
    /// </para>
    /// <para>
    /// Every decline OF THE COMPARISON carries this reason — all three exits of
    /// the ordering path. It is not a claim about every proof whose operator is
    /// an ordering: an OPERAND this encoder cannot state refuses while that
    /// operand is encoded, before any operator is read, and keeps its own
    /// reason. A refused string literal is the one a reader meets first, and
    /// <c>&gt;=</c> and <c>==</c> report it identically, which is what makes it
    /// the operand's fault rather than the operator's.
    /// </para>
    /// <para>
    /// A decline that is neither an ordering nor an <c>==</c> carries this
    /// reason too — <c>LocalDateTime</c> arithmetic, a projection the tier cannot
    /// model such as a civil component of a date (ADR-0029), a slot whose
    /// written term names a different timeline, a member whose receiver does
    /// not encode as a sequence. Each is a construct the tier cannot state,
    /// which is what this reason says. <see cref="EqualityInexpressible"/>
    /// answers for an <c>==</c> and for nothing else.
    /// </para>
    /// </summary>
    RefusedOperator,
    CallDepthExceeded,
    EncoderError,

    /// <summary>Execution stopped for allocation, cancellation or time resources; no domain outcome was measured.</summary>
    OperationalResourceFailure,

    /// <summary>
    /// A <c>verify … forall</c> claim holds over unbounded ℤ but the engine could not establish
    /// <em>defect-freedom</em> over the quantified domain (ADR-0009): an integer
    /// <c>+ - *</c> intermediate can overflow its runtime width. Because the
    /// generated code checks and <em>throws</em>, a bare <c>Verified</c> would
    /// over-claim, so the outcome is <c>Refused</c> carrying this reason and
    /// TRULIC3016, with a bound-the-input hint. A widenable "can't-yet": a
    /// <c>where</c> clause / <c>check</c> that bounds the domain closes it.
    /// </summary>
    DefectFreedomUnproven,

    /// <summary>
    /// The claim is well-formed and within the tier's scope, but the discharge
    /// path that would close it is implementation-deferred — the result is
    /// honestly not <c>Verified</c> rather than silently <c>Verified</c>.
    /// <para>
    /// Three paths report it. The invariant-preservation generator, when an
    /// arrow's field-assignment set overlaps the check's referenced-field set;
    /// that use will retire as the SMT discharge path lands. The
    /// sampler, when its interpreter meets a construct it has no case for. And
    /// the sampler again when it reaches no verdict at all — a binding no
    /// generator covers yet (#279), or a run where no sample reached the
    /// assertions. The last two are <c>Refused</c> rather than
    /// <c>Unverified</c>, and <c>State</c> is what carries that difference:
    /// this reason says only that nothing was discharged.
    /// </para>
    /// </summary>
    DischargeDeferred,

    /// <summary>
    /// A <c>verify … forall</c> claim transitively reaches an <c>extern</c> declaration, whose
    /// C# body the SMT encoder cannot see through. The claim can never be
    /// discharged symbolically, so the outcome is <c>Unverified</c> carrying
    /// this reason and TRULIC3013 — distinct, at the report layer, from a
    /// <c>RefusedOperator</c> (a widenable "can't-yet"), without reopening the
    /// locked four-state model. Executable obligations on the extern boundary
    /// are expressed as <c>verify</c> rows without <c>forall</c>, which run against
    /// the bundled impl.
    /// </summary>
    ExternTaint,

    /// <summary>
    /// The claim reaches a body the tier cannot read, and the callee is not an
    /// <c>extern</c>. For Z3 that is a call into an imported pure
    /// helper this tier does not yet inline (#66); for the sampler it is
    /// a target that declares no body for the interpreter to run. Nothing here
    /// is permanent: a readable body closes it. The outcome is <c>Refused</c>
    /// carrying this reason.
    /// <para>
    /// Distinct from <see cref="RefusedOperator"/> on purpose. A reader who
    /// ranks demand by reason must be able to tell "the tier cannot state this
    /// operator" from "the tier cannot see this body": the two are closed by
    /// different work. Distinct from <see cref="ExternTaint"/> for the opposite
    /// reason — that one is a can't-ever.
    /// </para>
    /// </summary>
    OutOfModuleCall,

    /// <summary>
    /// The obligation's subject is a <em>recursive envelope</em> — a
    /// shape/entity that transitively contains itself through its fields
    /// (#399 case 2). Recursive generic types are allowed (they emit as
    /// recursive C# generic records and terminate — codegen does not
    /// monomorphize), but the SMT encoder maps every envelope to a single
    /// uninterpreted sort, which cannot model a self-referential structure
    /// soundly. Rather than discharge such an obligation against an opaque sort
    /// and risk a misleading <c>Verified</c>, the outcome is <c>Refused</c>
    /// carrying this reason — the honest four-state result, matching the
    /// purity-gate precedent (allow the types, refuse the proofs). Loosening
    /// later (Z3 recursive datatypes) is non-breaking.
    /// </summary>
    RecursiveEnvelope,

    /// <summary>
    /// The obligation reaches an <c>==</c> whose §3.7.5 declared equality the
    /// SMT encoder cannot expand (#367): a collection, envelope, union, trait,
    /// bare type parameter, or a name two visible declarations claim with
    /// differing structure. Shapes expand field-wise and entities to their
    /// identity projection (<c>eq(a, b) ⇔ id(a) = id(b)</c>); everything else
    /// would be discharged against an opaque sort whose <c>=</c> is not the
    /// declared equality, so the outcome is <c>Refused</c> carrying this reason.
    /// A widenable "can't-yet": a datatype / sequence encoding for the position
    /// closes it.
    /// <para>
    /// The reason is the EQUALITY family and nothing else: every refusal it
    /// carries is raised while an <c>==</c> is expanded. A refusal the encoder
    /// raises anywhere else — an ordering, a projection, an operand, a slot —
    /// carries <see cref="RefusedOperator"/>, which is what makes a count of
    /// this reason a count of demand for a datatype or sequence encoding.
    /// </para>
    /// </summary>
    EqualityInexpressible,

    /// <summary>
    /// A decision table's row predicates leave a <em>bounded</em> gap in the
    /// input domain (#394): the negated coverage disjunction is SAT, and every
    /// uncovered point lies inside the range the table's thresholds bound (no
    /// unbounded tail). Because the domain is compositionally bounded, §4.7.3
    /// makes the missing case an error — the outcome is <c>Failed</c> carrying
    /// this reason and a <see cref="WitnessModel"/> naming an uncovered input.
    /// </summary>
    TableCoverageGap,

    /// <summary>
    /// A decision-table row can never match under first-match semantics (#394):
    /// <c>rowᵢ ∧ ¬(⋁ rows&lt;ᵢ)</c> is UNSAT, so an earlier row (or set of rows)
    /// fully shadows it. The row is dead code — the outcome is <c>Failed</c>
    /// carrying this reason. Partial overlap (the row still matches some input)
    /// stays permitted under first-match and is not flagged.
    /// </summary>
    TableRowUnreachable,

    /// <summary>
    /// A decision table's uncovered region extends to an <em>unbounded</em>
    /// tail (#394): the thresholds do not bound the domain, so proving totality
    /// requires a wildcard catch-all row. §4.7.3 keeps this the open-domain
    /// case — a TRULIC2014 <em>warning</em>, not an error — so the verify tier
    /// declines to certify totality: the outcome is <c>Refused</c> carrying
    /// this reason rather than a silent pass or a false Failed. Adding a
    /// wildcard row (or bounding the domain) closes it.
    /// </summary>
    TableDomainOpen,

    /// <summary>
    /// A member of a guarded chain (#744) is never taken: an arrow whose guard
    /// the earlier arrows' guards cover for every input it admits (or that no
    /// input satisfies), or an <c>otherwise</c> the chain's guards leave no
    /// input for. Dead under first match, as an unreachable decision-table row
    /// is; the outcome is <c>Failed</c> carrying this reason.
    /// </summary>
    TransitionArrowUnreachable,

    /// <summary>
    /// The sampler's interpreter contradicts Z3 on a forall claim (#1049): Z3's
    /// counterexample holds when run (<c>Unverified</c>), or a sample fails a
    /// claim Z3 proved (<c>Failed</c>, with the run's counterexample). The
    /// toolchain is at fault, and <c>TRULIC3024</c> reports it.
    /// </summary>
    ToolchainDisagreement,
}

/// <summary>
/// A reference to a symbol or proof a VC's discharge depended on. Populated
/// on every discharged module VC for #207's cache-key invalidation;
/// <see cref="ContentHash"/> is the xxHash64 of the symbol's canonical
/// source text (the exact algorithm is implementation-deferred per
/// ADR-0003 §Open questions).
/// </summary>
public sealed record ConsumedRef(string Symbol, ulong ContentHash);

/// <summary>
/// A counter-example value the solver returned on SAT-failure. Populated
/// on <see cref="VerificationFailureReason.InvariantViolated"/> and
/// <see cref="VerificationFailureReason.MatchInputUncovered"/>, and on a
/// verified <see cref="ModuleVcClaim.TransitionFallthrough"/> row as the input
/// that reaches <c>otherwise</c> (#744); null on
/// UNSAT-failures (dead variant, uninhabited type) where there is no
/// witness to render.
///
/// <para>The discriminated union is encoded as a kind tag plus optional
/// payload fields. <see cref="Kind"/> determines which payload field is
/// meaningful; consumers pattern-match on it. The shape mirrors the
/// `Witness` field allocated in <c>docs/spec/doc-artifact.schema.json</c>.</para>
/// </summary>
public sealed record WitnessModel(
    WitnessKind Kind,
    string? PrimitiveValue = null,
    string? VariantName = null,
    IReadOnlyDictionary<string, WitnessModel>? Fields = null,
    IReadOnlyList<WitnessModel>? Elements = null)
{
    /// <summary>
    /// Equality with deep comparison of <see cref="Fields"/> and
    /// <see cref="Elements"/>. The compiler-generated record equality
    /// falls back to reference equality on dictionaries and lists, which
    /// would break consumer deduplication of identical witnesses.
    /// </summary>
    public bool Equals(WitnessModel? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Kind == other.Kind
            && PrimitiveValue == other.PrimitiveValue
            && VariantName == other.VariantName
            && FieldsEqual(Fields, other.Fields)
            && ElementsEqual(Elements, other.Elements);
    }

    public override int GetHashCode()
    {
        var hash = new System.HashCode();
        hash.Add(Kind);
        hash.Add(PrimitiveValue);
        hash.Add(VariantName);
        if (Fields is not null)
        {
            // FieldsEqual is order-independent (dictionary lookup by key), so
            // the hash must be too. XOR is commutative + associative, so the
            // accumulated combiner is invariant under insertion order.
            int fieldsHash = 0;
            foreach (var kv in Fields)
            {
                fieldsHash ^= System.HashCode.Combine(kv.Key, kv.Value);
            }
            hash.Add(fieldsHash);
        }
        if (Elements is not null)
        {
            foreach (var e in Elements) hash.Add(e);
        }
        return hash.ToHashCode();
    }

    private static bool FieldsEqual(
        IReadOnlyDictionary<string, WitnessModel>? a,
        IReadOnlyDictionary<string, WitnessModel>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out var bv)) return false;
            if (kv.Value != bv) return false;
        }
        return true;
    }

    private static bool ElementsEqual(
        IReadOnlyList<WitnessModel>? a,
        IReadOnlyList<WitnessModel>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }
}

/// <summary>
/// Discriminator for <see cref="WitnessModel"/>.
/// </summary>
public enum WitnessKind
{
    /// <summary>Integer / Decimal / Boolean / String literal rendered as text.</summary>
    Primitive,

    /// <summary>Shape or entity instance; field assignments live in <see cref="WitnessModel.Fields"/>.</summary>
    Shape,

    /// <summary>Union variant; tag in <see cref="WitnessModel.VariantName"/>, payload in <see cref="WitnessModel.Fields"/>.</summary>
    Variant,

    /// <summary>Bounded list; elements in <see cref="WitnessModel.Elements"/>.</summary>
    List,
}
