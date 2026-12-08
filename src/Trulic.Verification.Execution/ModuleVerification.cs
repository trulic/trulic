using System.Collections.Generic;

namespace Trulic.Verification;

public enum ModuleVcClaim
{
    None,
    RejectionCompleteness,
    InvariantPreservation,
    CheckSatisfiability,
    MatchExhaustivenessUnderGuards,

    DecisionTableCoverage,

    DecisionTableReachability,

    TransitionArrowReachability,

    TransitionFallthrough,

    AliasLanding,

    OutcomeReachability,
}

public enum VcTier
{
    Instant,

    Fast,

    Background,
}

public enum VerificationFailureReason
{
    RejectionVariantDead,

    RejectionProducibilityUnknown,

    InvariantViolated,
    TypeUninhabited,
    MatchInputUncovered,
    ProofDisproven,
    TimeoutInDischarge,

    SolverIncomplete,

    RefusedOperator,
    CallDepthExceeded,
    EncoderError,

    OperationalResourceFailure,

    DefectFreedomUnproven,

    DischargeDeferred,

    ExternTaint,

    OutOfModuleCall,

    RecursiveEnvelope,

    EqualityInexpressible,

    TableCoverageGap,

    TableRowUnreachable,

    TableDomainOpen,

    TransitionArrowUnreachable,

    ToolchainDisagreement,
}

public sealed record ConsumedRef(string Symbol, ulong ContentHash);

public sealed record WitnessModel(
    WitnessKind Kind,
    string? PrimitiveValue = null,
    string? VariantName = null,
    IReadOnlyDictionary<string, WitnessModel>? Fields = null,
    IReadOnlyList<WitnessModel>? Elements = null)
{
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

public enum WitnessKind
{
    Primitive,

    Shape,

    Variant,

    List,
}
