namespace Trulic.Verification;

/// <summary>
/// Kind of verification entry an <see cref="EntryDescriptor"/> represents.
/// Distinct from <see cref="ModuleVcClaim"/> — the kind tells the LSP
/// surface whether a row is a hand-written <c>verify</c>, a property-based
/// <c>proof</c> / <c>conjecture</c>, or a synthesised whole-module VC; the
/// claim further breaks down module VCs by family (ADR-0003).
/// </summary>
public enum EntryKind
{
    /// <summary>Hand-written <c>verify</c> assertion.</summary>
    Verify,

    /// <summary>Property-based <c>proof</c> discharged via SMT.</summary>
    Proof,

    /// <summary>Property-based <c>conjecture</c> discharged via sampling.</summary>
    Conjecture,

    /// <summary>Whole-module VC synthesised under ADR-0003.</summary>
    ModuleVc,
}

/// <summary>
/// Pre-execution metadata for one verification entry. Published by
/// <c>IncrementalDriver.ListEntries</c> so the LSP scheduler (ADR-0004)
/// can route entries to the right execution lane (instant inline,
/// fast/background async pool), invalidate by Logic-Hash diff on edits,
/// and short-circuit cache hits without paying the discharge cost.
/// </summary>
/// <param name="Name">Stable identifier matching <see cref="VerificationResult.EntryName"/>.</param>
/// <param name="SourceFile">Path to the originating <c>.trulic</c> file.</param>
/// <param name="Line">Source line of the entry's anchor (verify block, proof block, etc.).</param>
/// <param name="Column">Source column of the entry's anchor.</param>
/// <param name="TargetFunction">Module-qualified FQN of the function under verification.</param>
/// <param name="Kind">Distinguishes verify / proof / conjecture / module-VC rows for UI rendering.</param>
/// <param name="Tier">
/// Tier classification metadata (ADR-0003). The scheduler reads this; the
/// driver itself does not branch on it.
/// </param>
/// <param name="LogicHash">
/// Transitive Logic Hash of the target function (#207). Cache short-circuit
/// key and the diffing primitive for the cancel-by-Logic-Hash-diff
/// policy (ADR-0004).
/// </param>
/// <param name="Claim">
/// Module-VC claim family when <paramref name="Kind"/> is
/// <see cref="EntryKind.ModuleVc"/>; <see cref="ModuleVcClaim.None"/>
/// otherwise.
/// </param>
public sealed record EntryDescriptor(
    string Name,
    string SourceFile,
    int Line,
    int Column,
    string TargetFunction,
    EntryKind Kind,
    VcTier Tier,
    ulong LogicHash,
    ModuleVcClaim Claim = ModuleVcClaim.None);
