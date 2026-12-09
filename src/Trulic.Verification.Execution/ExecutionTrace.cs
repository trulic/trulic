using System.Collections.Generic;

namespace Trulic.Verification;

public sealed record BindingValue(int BindingId, string Name, string RenderedValue, bool Pii);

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
