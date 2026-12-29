using System;
using System.Collections.Generic;

namespace Trulic.Verification;

public sealed record SampleMeasurement(int Attempts, int Excluded, int Lost, int Executions, int Reused,
    IReadOnlyList<int> Accepted)
{
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal SampleObservation?[]? Observations { get; init; }

    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? ReviewCounterexample { get; init; }
}

internal sealed record SampleObservation(string Inputs, string Outputs);

/// <summary>The digests that a decision review compares. <see cref="Reused"/> is the outcome that an earlier run recorded.</summary>
internal sealed record ReviewObservation(string Inputs, string Outputs)
{
    internal (Trulic.Runtime.Internal.Verification.CallExit? Exit, string? Shown)? Reused { get; init; }
}

internal sealed record RecordedStep(string? Before, string? After, string? Outcome,
    IReadOnlyList<(string Path, string Value)> Changes, IReadOnlyList<string> Events, string? Mismatch, string? MismatchValue);

public sealed record Delivery(string Sender, string Event, string Recipient, string Key);

public enum VerificationState
{
    Verified,

    Failed,

    Unverified,

    Refused,
}

public sealed record ProofAssumption(string Name, int Line, int Column);

public sealed record ProofObligationEvidence(
    int Line,
    int Column,
    bool IsVacuous,
    IReadOnlyList<ProofAssumption> CoreAssumptions,
    IReadOnlyList<ProofAssumption> UnusedAssumptions);

public enum ProofEvidenceAvailability
{
    Available,
    Unavailable,
}

public sealed record ProofEvidenceReport(
    ProofEvidenceAvailability Availability,
    IReadOnlyList<ProofObligationEvidence> Obligations);

public enum CrossCheckKind
{
    Confirmed,

    Disputed,

    NotRun,

    EmptyDomain,
}

public sealed record CrossCheck(CrossCheckKind Kind, string Detail, int? Cases = null);

public sealed record ConfirmedDefect(DefectKind Kind, int? FilterLine = null, int? FilterColumn = null);

public sealed record ThrownValidation(
    string OwnerName,
    string RejectionKind,
    string? CheckLabel = null,
    string? ErrorMessage = null);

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
    CrossCheck? CrossCheck = null,
    string? Help = null,
    Trulic.Runtime.Internal.Verification.ClaimKind? ClaimKind = null,
    string? SolverRefusal = null,
    ThrownValidation? ThrownValidation = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ConfirmedDefect? Defect = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal SampleMeasurement? Sample { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal RecordedStep? Step { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal ReviewObservation? ReviewObservation { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<int>? SolverInputs { get; init; }

    public IReadOnlyList<Delivery> Deliveries { get; init; } = [];
    public string? FlowTrace { get; init; }

    public bool Equals(VerificationResult? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return EntryName == other.EntryName
            && SourceFile == other.SourceFile
            && Line == other.Line
            && Column == other.Column
            && FlowTrace == other.FlowTrace
            && System.Linq.Enumerable.SequenceEqual(Deliveries, other.Deliveries)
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
            && Equals(Subject, other.Subject)
            && Equals(CrossCheck, other.CrossCheck)
            && Help == other.Help
            && ClaimKind == other.ClaimKind
            && SolverRefusal == other.SolverRefusal
            && Equals(ThrownValidation, other.ThrownValidation)
            && Equals(Defect, other.Defect)
            && TraceHashesEqual(TraceHashes, other.TraceHashes)
            && SequenceEqual(BranchPath, other.BranchPath)
            && TraceEqual(Trace, other.Trace)
            && CallsEqual(Calls, other.Calls)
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
        hash.Add(FlowTrace);
        foreach (var delivery in Deliveries) hash.Add(delivery);
        hash.Add(Subject);
        hash.Add(CrossCheck);
        hash.Add(Help);
        hash.Add(ClaimKind);
        hash.Add(SolverRefusal);
        hash.Add(ThrownValidation);
        hash.Add(Defect);
        if (TraceHashes is not null)
        {
            foreach (var h in TraceHashes)
                hash.Add(h);
        }
        if (BranchPath is not null)
        {
            hash.Add(BranchPath.Count);
            foreach (var step in BranchPath)
                hash.Add(step);
        }
        if (Trace is not null)
        {
            hash.Add(Trace.Bindings.Count);
            foreach (var b in Trace.Bindings)
                hash.Add(b);
            hash.Add(Trace.Branches.Count);
            foreach (var step in Trace.Branches)
                hash.Add(step);
        }
        if (Calls is not null)
        {
            hash.Add(Calls.Count);
            foreach (var call in Calls)
                AddCallHash(ref hash, call);
        }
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

    private static bool TraceEqual(ExecutionTrace? a, ExecutionTrace? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return SequenceEqual(a.Bindings, b.Bindings) && SequenceEqual(a.Branches, b.Branches);
    }

    private static bool CallsEqual(IReadOnlyList<CallRecord>? a, IReadOnlyList<CallRecord>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var left = a[i];
            var right = b[i];
            if (left.Function != right.Function
                || left.ChecksReached != right.ChecksReached
                || left.BodyEntered != right.BodyEntered
                || left.LastLine != right.LastLine
                || left.Exit != right.Exit
                || left.Result != right.Result
                || left.PathFrom != right.PathFrom
                || left.PathTo != right.PathTo
                || left.Parent != right.Parent
                || left.CheckClause != right.CheckClause
                || left.RejectionType != right.RejectionType
                || !SequenceEqual(left.Arguments, right.Arguments)
                || !SequenceEqual(left.Capabilities, right.Capabilities))
                return false;
        }
        return true;
    }

    private static void AddCallHash(ref HashCode hash, CallRecord call)
    {
        hash.Add(call.Function);
        hash.Add(call.ChecksReached);
        hash.Add(call.BodyEntered);
        hash.Add(call.LastLine);
        hash.Add(call.Exit);
        hash.Add(call.Result);
        hash.Add(call.PathFrom);
        hash.Add(call.PathTo);
        hash.Add(call.Parent);
        hash.Add(call.CheckClause);
        hash.Add(call.RejectionType);
        hash.Add(call.Arguments.Count);
        foreach (var arg in call.Arguments) hash.Add(arg);
        hash.Add(call.Capabilities.Count);
        foreach (var cap in call.Capabilities) hash.Add(cap);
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
        int acc = refs.Count;
        foreach (var r in refs)
        {
            acc ^= r.GetHashCode();
        }
        return acc;
    }
}
