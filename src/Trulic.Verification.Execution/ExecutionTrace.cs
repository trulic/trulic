using System.Collections.Generic;

namespace Trulic.Verification;

public sealed record BindingValue(int BindingId, string Name, string RenderedValue, IReadOnlyList<string> Tags)
{
    public bool Equals(BindingValue? other) =>
        other is not null && BindingId == other.BindingId && Name == other.Name
        && RenderedValue == other.RenderedValue && Tags.SequenceEqual(other.Tags);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(BindingId);
        hash.Add(Name);
        hash.Add(RenderedValue);
        foreach (var tag in Tags) hash.Add(tag);
        return hash.ToHashCode();
    }
}

public sealed record BranchStep(int BranchId, int OutcomeId);

public sealed record CallRecord(
    string Function,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<CallCapability> Capabilities,
    int ChecksReached,
    bool BodyEntered,
    int LastLine,
    Trulic.Runtime.Internal.Verification.CallExit? Exit,
    string? Result,
    int PathFrom,
    int PathTo,
    int Parent = -1)
{
    public int? CheckClause { get; init; }

    public string? RejectionType { get; init; }

    /// <summary>When the first call argument is a union variant, type union, or enum, its runtime case name (#1740).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? ReceiverCase { get; init; }

    internal bool AbsentReceiver { get; init; }

    /// <summary>For a record receiver (first argument), runtime case names of its union/enum properties by property name (#1740).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyDictionary<string, string>? ReceiverFieldCases { get; init; }
}

public sealed record CallSpan(int From, int To);

public sealed record CallCapability(string Name, string Value);

public sealed record ExecutionTrace(
    IReadOnlyList<BindingValue> Bindings,
    IReadOnlyList<BranchStep> Branches)
{
    public static readonly ExecutionTrace Empty =
        new(System.Array.Empty<BindingValue>(), System.Array.Empty<BranchStep>());

    public bool IsEmpty => Bindings.Count == 0 && Branches.Count == 0;
}
