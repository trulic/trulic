using System;
using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// Outcome states produced by the unified verification runtime
/// (ADR-0002). The four-state model is locked from #200's grilling.
/// </summary>
public enum VerificationState
{
    /// <summary>Runner executed and assertion held.</summary>
    Verified,

    /// <summary>Runner executed and assertion did not hold.</summary>
    Failed,

    /// <summary>
    /// Runner timeout, runtime defect inside an assertion body, or an
    /// undischargeable forall claim.
    /// </summary>
    Unverified,

    /// <summary>
    /// Encoder or runner deliberately declined (e.g. raw-<c>String</c> sampling refusal).
    /// </summary>
    Refused,
}

/// <summary>An encoded source precondition considered by an unsat-core solve.</summary>
public sealed record ProofAssumption(string Name, int Line, int Column);

/// <summary>
/// Unsat-core evidence for one assertion in a verified proof. A vacuous
/// obligation has a core that excludes the negated assertion goal.
/// </summary>
public sealed record ProofObligationEvidence(
    int Line,
    int Column,
    bool IsVacuous,
    IReadOnlyList<ProofAssumption> CoreAssumptions,
    IReadOnlyList<ProofAssumption> UnusedAssumptions);

/// <summary>Whether the requested evidence solve produced a complete result.</summary>
public enum ProofEvidenceAvailability
{
    Available,
    Unavailable,
}

/// <summary>
/// The result of an explicitly requested evidence solve. A null report means
/// that the caller did not request evidence.
/// </summary>
public sealed record ProofEvidenceReport(
    ProofEvidenceAvailability Availability,
    IReadOnlyList<ProofObligationEvidence> Obligations);

/// <summary>What the run said about a forall claim Z3 answered (#1049).</summary>
public enum CrossCheckKind
{
    /// <summary>The run agrees with Z3: its counterexample fails when run, or
    /// every sample of a proven claim holds.</summary>
    Confirmed,

    /// <summary>The run contradicts Z3. The toolchain is at fault, and
    /// <c>TRULIC3024</c> reports it.</summary>
    Disputed,

    /// <summary>The run could not answer, and <see cref="CrossCheck.Detail"/>
    /// says why.</summary>
    NotRun,

    /// <summary>No sample reached a proven claim's domain, and Z3 finds no
    /// input in it either: the claim holds vacuously, and <c>TRULIC3025</c>
    /// reports it.</summary>
    EmptyDomain,
}

/// <summary>
/// The cross-check of a forall claim Z3 answered against the sampler's
/// interpreter (#1049): Z3's counterexample replayed, or the proven claim
/// sampled. Null on a claim Z3 did not answer and on every other row.
/// </summary>
/// <param name="Cases">The runs that agreed with Z3: one for a confirmed
/// counterexample or a domain input Z3 supplied, the sampled cases for a
/// proven claim. Null when nothing ran, the run disagreed, or the domain is
/// empty.</param>
public sealed record CrossCheck(CrossCheckKind Kind, string Detail, int? Cases = null);

/// <summary>
/// The runtime's result record per executed verification entry. One
/// record per <c>verify</c> assertion, per <c>verify … forall</c>
/// claim, and per whole-module VC (ADR-0003). Severity rendering happens
/// at diagnostic emission, not here.
/// </summary>
/// <param name="EntryName">Manifest entry name (function or transition + block label).</param>
/// <param name="SourceFile">Path to the <c>.trulic</c> source file.</param>
/// <param name="Line">Source line of the verify block / assertion.</param>
/// <param name="Column">Source column of the verify block / assertion.</param>
/// <param name="State">Four-state outcome.</param>
/// <param name="Message">Optional human-readable detail (failure reason, refusal cause, etc.).</param>
/// <param name="Actual">Actual value rendered for <c>failed</c> outcomes; null otherwise.</param>
/// <param name="Expected">Expected value rendered for <c>failed</c> outcomes; null otherwise.</param>
/// <param name="TraceHashes">
/// xxHash64 trace hashes recorded during execution (#42). <see langword="null"/>
/// when the Run delegate emitted no <c>RecordBranch</c> calls (a function
/// without branch sites or whose verify did not trigger any branch).
/// Part of the result's identity; source coverage and the outcome
/// obligation read <paramref name="BranchPath"/> instead.
/// </param>
/// <param name="TargetFunction">Outcome owner key; see Outcome owners and entry domains in the language reference.</param>
/// <param name="Claim">
/// Module-VC claim family this row belongs to (ADR-0003). <see cref="ModuleVcClaim.None"/>
/// for verify and forall rows.
/// </param>
/// <param name="Reason">
/// Why a non-<c>Verified</c> outcome occurred. Null on <c>Verified</c>,
/// except on a sampled forall claim (<see cref="SampledCases"/> set), where it
/// names why Z3 refused the proof, and on a proven forall claim whose outcome
/// query stopped on a resource limit, where it is
/// <see cref="VerificationFailureReason.OperationalResourceFailure"/>: the
/// proof stands, and the claim credits no outcome.
/// Populated by both the unified runtime (refused / unverified paths)
/// and the module-VC generator (every failure / refusal / encoder error).
/// <para>
/// One kind of row is the exception, and it is named rather than closed: an
/// EXECUTED <c>verify</c> assertion reports through <see cref="Actual"/> and
/// <see cref="Expected"/>, which is a different shape from a reason. A reason
/// says which tier declined and what work closes the row; a verify row was not
/// declined, it ran. <c>RefusalCensusTests</c> measures the exception over the
/// whole tracked corpus so it stays a decision (#897).
/// </para>
/// </param>
/// <param name="Witness">
/// Counter-example value on SAT-failure (invariant violated, match input
/// uncovered). Null on UNSAT-failures and on verified / refused rows.
/// </param>
/// <param name="ConsumedSymbols">
/// Symbols whose definition the discharge consumed; null on rows that
/// did not enter the Z3 path (verify-block rows). Populated on every
/// discharged module VC regardless of outcome (input to #207's cache key).
/// </param>
/// <param name="ConsumedProofs">
/// Verified proofs whose conclusions were asserted as axioms during this
/// discharge (ADR-0003 §Proofs as axioms — verified only).
/// </param>
/// <param name="ProofEvidence">
/// Per-assertion unsat-core evidence for a verified proof. Null when evidence
/// was not requested; an unavailable report means the separate solve returned
/// unknown.
/// </param>
/// <param name="Tier">Tier classification metadata for #276's scheduler.</param>
/// <param name="BranchPath">
/// The ordered (branchId, outcomeId) sequence recorded while this entry's
/// Run delegate executed; null when no branch fired (straight-line body)
/// or the row never executed (cache hit, refused). Source-level coverage
/// aggregates it into per-decision taken-outcome sets against the
/// emission-time branch table. Excluded from equality for the same reason
/// as <paramref name="Trace"/>.
/// </param>
/// <param name="Trace">
/// Value-level execution trace (#344) — the branch path taken and the
/// rendered binding values captured during an on-failure re-run. Null on
/// normal runs (capture is paid only when re-running a failed entry).
/// Diagnostic-only: deliberately excluded from <see cref="Equals(VerificationResult?)"/>
/// and <see cref="GetHashCode"/> so a captured trace never perturbs a
/// result's equality or #207's cache identity.
/// </param>
/// <param name="Calls">
/// The body-entry record of every call of an instrumented function the
/// entry's run made, in call order (#1281); null when the run called none
/// (a row whose input fails its alias before the call) or never executed.
/// Source-level coverage reads from it which functions a row ran, and how
/// far. Excluded from equality for the same reason as
/// <paramref name="BranchPath"/>.
/// </param>
/// <param name="Subject">
/// Which of <paramref name="Calls"/> the row's subject made, as its run
/// marked them (review B6): the function row's call of its function and the
/// calls inside it, or the calls a transition row's guards and updates made.
/// Alias rows mark the conversion after their input evaluates.
/// Null when the run marked no subject: a row whose input
/// threw before its subject began, or a run that never executed. Coverage
/// credits a function only with the calls inside it. Excluded from equality
/// with <paramref name="Calls"/>.
/// </param>
/// <param name="SampledCases">
/// The cases the sampler ran for a forall claim Z3 refused; null when Z3
/// answered the claim, and on every other row. Its presence is what makes a
/// Verified forall claim "sampled" rather than "proven".
/// </param>
/// <param name="CrossCheck">
/// What the sampler's interpreter said about a forall claim Z3 answered
/// (#1049); null on every other row.
/// </param>
public sealed record VerificationResult(
    string EntryName,
    string SourceFile,
    int Line,
    int Column,
    VerificationState State,
    string? Message = null,
    string? Actual = null,
    string? Expected = null,
    IReadOnlyList<ulong>? TraceHashes = null,
    string TargetFunction = "",
    ModuleVcClaim Claim = ModuleVcClaim.None,
    VerificationFailureReason? Reason = null,
    WitnessModel? Witness = null,
    IReadOnlyList<ConsumedRef>? ConsumedSymbols = null,
    IReadOnlyList<ConsumedRef>? ConsumedProofs = null,
    ProofEvidenceReport? ProofEvidence = null,
    VcTier? Tier = null,
    IReadOnlyList<BranchStep>? BranchPath = null,
    ExecutionTrace? Trace = null,
    int? SampledCases = null,
    IReadOnlyList<CallRecord>? Calls = null,
    CallSpan? Subject = null,
    CrossCheck? CrossCheck = null)
{
    /// <summary>
    /// Value equality on every property, with element-wise comparison of
    /// the collection-typed fields. The compiler-generated record equality
    /// falls back to reference equality on <c>IReadOnlyList&lt;T&gt;</c>,
    /// which would make two rows that recorded identical trace sequences in
    /// fresh lists unequal, and would break #207's cache deduplication of identical
    /// <see cref="ConsumedSymbols"/> / <see cref="ConsumedProofs"/> sets.
    ///
    /// <para><see cref="TraceHashes"/> is compared as an ordered sequence
    /// (execution order is part of the trace's identity for #42), while
    /// <see cref="ConsumedSymbols"/> and <see cref="ConsumedProofs"/> are
    /// compared as multi-sets — the documented set semantics, so two
    /// discharges that consumed the same dependencies in different
    /// encoder-internal orders hash and compare equal for #207's cache.</para>
    /// </summary>
    public bool Equals(VerificationResult? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return EntryName == other.EntryName
            && SourceFile == other.SourceFile
            && Line == other.Line
            && Column == other.Column
            && State == other.State
            && Message == other.Message
            && Actual == other.Actual
            && Expected == other.Expected
            && TargetFunction == other.TargetFunction
            && Claim == other.Claim
            && Reason == other.Reason
            && Equals(Witness, other.Witness)
            && Tier == other.Tier
            && SampledCases == other.SampledCases
            && Equals(CrossCheck, other.CrossCheck)
            && TraceHashesEqual(TraceHashes, other.TraceHashes)
            && ConsumedRefsBagEqual(ConsumedSymbols, other.ConsumedSymbols)
            && ConsumedRefsBagEqual(ConsumedProofs, other.ConsumedProofs)
            && ProofEvidenceEqual(ProofEvidence, other.ProofEvidence);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(EntryName);
        hash.Add(SourceFile);
        hash.Add(Line);
        hash.Add(Column);
        hash.Add(State);
        hash.Add(Message);
        hash.Add(Actual);
        hash.Add(Expected);
        hash.Add(TargetFunction);
        hash.Add(Claim);
        hash.Add(Reason);
        hash.Add(Witness);
        hash.Add(Tier);
        hash.Add(SampledCases);
        hash.Add(CrossCheck);
        if (TraceHashes is not null)
        {
            foreach (var h in TraceHashes)
                hash.Add(h);
        }
        // ConsumedSymbols / ConsumedProofs are multi-sets; XOR is
        // commutative + associative so the fold is invariant under order.
        hash.Add(ConsumedRefsBagHash(ConsumedSymbols));
        hash.Add(ConsumedRefsBagHash(ConsumedProofs));
        if (ProofEvidence is not null)
        {
            hash.Add(ProofEvidence.Availability);
            hash.Add(ProofEvidence.Obligations.Count);
            foreach (var evidence in ProofEvidence.Obligations)
            {
                hash.Add(evidence.Line);
                hash.Add(evidence.Column);
                hash.Add(evidence.IsVacuous);
                hash.Add(evidence.CoreAssumptions.Count);
                foreach (var assumption in evidence.CoreAssumptions) hash.Add(assumption);
                hash.Add(evidence.UnusedAssumptions.Count);
                foreach (var assumption in evidence.UnusedAssumptions) hash.Add(assumption);
            }
        }
        return hash.ToHashCode();
    }

    private static bool SequenceEqual<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(a[i], b[i])) return false;
        }
        return true;
    }

    private static bool ProofEvidenceEqual(
        ProofEvidenceReport? a,
        ProofEvidenceReport? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null
            || a.Availability != b.Availability
            || a.Obligations.Count != b.Obligations.Count) return false;
        for (var i = 0; i < a.Obligations.Count; i++)
        {
            var left = a.Obligations[i];
            var right = b.Obligations[i];
            if (left.Line != right.Line
                || left.Column != right.Column
                || left.IsVacuous != right.IsVacuous
                || !SequenceEqual(left.CoreAssumptions, right.CoreAssumptions)
                || !SequenceEqual(left.UnusedAssumptions, right.UnusedAssumptions))
                return false;
        }
        return true;
    }

    private static bool TraceHashesEqual(IReadOnlyList<ulong>? a, IReadOnlyList<ulong>? b)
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

    private static bool ConsumedRefsBagEqual(IReadOnlyList<ConsumedRef>? a, IReadOnlyList<ConsumedRef>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        // Multi-set comparison: group both sides by ConsumedRef value and
        // require identical counts. ConsumedRef is a record so Equals /
        // GetHashCode already give value semantics for the grouping key.
        var counts = new Dictionary<ConsumedRef, int>(a.Count);
        foreach (var r in a)
        {
            counts.TryGetValue(r, out var n);
            counts[r] = n + 1;
        }
        foreach (var r in b)
        {
            if (!counts.TryGetValue(r, out var n) || n == 0) return false;
            counts[r] = n - 1;
        }
        return true;
    }

    private static int ConsumedRefsBagHash(IReadOnlyList<ConsumedRef>? refs)
    {
        if (refs is null) return 0;
        // Per-entry hashes XOR-folded into one value so the result is
        // invariant under enumeration order while still distinguishing
        // distinct multi-sets. Cardinality is seeded into the accumulator
        // so {x} and {x, x} differ (an entry that appears twice XORs to
        // zero on its own). The producers (ProofConjectureDispatcher,
        // ModuleVcGenerator) never emit null entries, so this and
        // ConsumedRefsBagEqual symmetrically trust the contract.
        int acc = refs.Count;
        foreach (var r in refs)
        {
            acc ^= r.GetHashCode();
        }
        return acc;
    }
}
