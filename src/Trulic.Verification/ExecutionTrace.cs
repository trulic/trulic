using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// A `let`/parameter binding captured during a value-level execution trace
/// (#344). <see cref="RenderedValue"/> is the value formatted at capture time;
/// when <see cref="Redacted"/> is true it is a placeholder marker because the
/// binding carries an <c>@PII</c> tag rather than the actual value.
/// </summary>
public sealed record BindingValue(int BindingId, string Name, string RenderedValue, bool Redacted);

/// <summary>
/// One branch decision taken during execution: the branch site id (assigned in
/// AST order, mirroring <c>BranchSites.Enumerate</c>) and the outcome id (which
/// arm/path was taken). #344.
/// </summary>
public sealed record BranchStep(int BranchId, int OutcomeId);

/// <summary>
/// The value-level execution trace captured when a verify entry is re-run on
/// failure (#344): the ordered binding values (the headline "why did this
/// produce that") and the ordered branch path taken. Bindings are
/// self-describing (each carries its source name and rendered value); the
/// branch path carries ids only.
/// </summary>
public sealed record ExecutionTrace(
    IReadOnlyList<BindingValue> Bindings,
    IReadOnlyList<BranchStep> Branches)
{
    /// <summary>An empty trace (no bindings, no branches recorded).</summary>
    public static readonly ExecutionTrace Empty = new(new List<BindingValue>(), new List<BranchStep>());

    /// <summary>True when nothing was captured — used to avoid attaching a no-op trace.</summary>
    public bool IsEmpty => Bindings.Count == 0 && Branches.Count == 0;
}
