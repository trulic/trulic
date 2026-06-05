using System.Collections.Generic;

namespace Trulic.Verification;

/// <summary>
/// A `let`/parameter binding captured during a value-level execution trace
/// (#344). <see cref="RenderedValue"/> is the value formatted at capture time.
/// <para>
/// <see cref="Pii"/> marks a binding whose source carries an <c>@PII</c> tag.
/// In a verify trace the value is still shown in clear — verify inputs are
/// authored, synthetic data, so the tag is purely an awareness annotation, not
/// a redaction trigger. (Redaction-at-emission for production replay tokens is
/// the deferred #202 path.)
/// </para>
/// </summary>
public sealed record BindingValue(int BindingId, string Name, string RenderedValue, bool Pii);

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
    /// <summary>An empty trace (no bindings, no branches recorded). Backed by
    /// immutable empty arrays so the shared singleton cannot be mutated via a
    /// cast back to a growable list.</summary>
    public static readonly ExecutionTrace Empty =
        new(System.Array.Empty<BindingValue>(), System.Array.Empty<BranchStep>());

    /// <summary>True when nothing was captured — used to avoid attaching a no-op trace.</summary>
    public bool IsEmpty => Bindings.Count == 0 && Branches.Count == 0;
}
