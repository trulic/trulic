using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// The claim kinds that produce verification result rows (ADR-0002's four
/// tiers). A manifest consumer reads this from a
/// <see cref="ClaimDescriptor"/> to say which tier it declined to discharge.
/// <para>
/// This restates the vocabulary <c>VerificationPolicy.trulic</c> declares
/// rather than reusing the generated union: the union type lives in the
/// verification assembly, and the manifest is emitted into the adopter's
/// assembly, which references only <c>Trulic.Runtime</c>. The policy side
/// bridges the two, the way <c>VerificationStatePolicy</c> bridges every
/// other runtime vocabulary onto the module.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public enum ClaimKind
{
    /// <summary>A <c>verify</c> assertion — the tier the manifest can run.</summary>
    Verify,

    /// <summary>A <c>verify … forall</c> claim: proven by Z3, or sampled when Z3 refuses.</summary>
    Forall,

    /// <summary>A whole-module verification condition, synthesized at discharge time.</summary>
    ModuleVc,
}
