namespace Trulic.Runtime.Verification;

/// <summary>
/// One entry in the per-module <c>__TrulicVerificationManifest</c>'s
/// <c>ClaimDescriptors</c> list, emitted by the source generator beside
/// <c>VerifyEntries</c>. Each descriptor corresponds to a single
/// <c>proof</c> or <c>conjecture</c> claim in the source <c>.trulic</c> file.
/// <para>
/// A descriptor carries no <c>Run</c> delegate, because the manifest alone
/// cannot discharge the claim. A consumer reports each descriptor as an
/// explicit skipped row naming <c>trulic compile verify</c>, so a whole
/// verification tier is a stated refusal and never an absence (ADR-0024).
/// </para>
/// <para>
/// Living in <c>Trulic.Runtime</c> (netstandard2.0) so the emitted manifest in
/// adopter assemblies can reference it without a transitive dependency on the
/// runtime executor or Z3.
/// </para>
/// </summary>
/// <param name="Name">
/// Stable test-style identifier for the claim — <c>proof_</c> or
/// <c>conjecture_</c> prefixed, matching the entry name the verification
/// runtime reports the discharged claim under.
/// </param>
/// <param name="SourceFile">Path to the <c>.trulic</c> source file.</param>
/// <param name="Line">Source line of the claim.</param>
/// <param name="Column">Source column of the claim.</param>
/// <param name="Block">The claim block's title (the string after the <c>proof</c> or <c>conjecture</c> keyword).</param>
/// <param name="Kind">
/// Which tier the claim belongs to. Only <see cref="ClaimKind.Proof"/> and
/// <see cref="ClaimKind.Conjecture"/> reach a descriptor: a whole-module
/// verification condition is synthesized at discharge time and carries no
/// source span, so it cannot become a navigable row.
/// </param>
/// <param name="TargetFunction">
/// Fully-qualified name of the function (or transition / projection) the claim
/// constrains.
/// </param>
public sealed record ClaimDescriptor(
    string Name,
    string SourceFile,
    int Line,
    int Column,
    string Block,
    ClaimKind Kind,
    string TargetFunction);
