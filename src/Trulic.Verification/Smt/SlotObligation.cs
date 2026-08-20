using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Whether a term can carry the obligations of the declared slot it is bound
/// into (#838). The encoder states this rule once, for every slot it binds, and
/// refuses where it cannot record the slot's side-conditions rather than
/// discharging past them (ADR-0009).
/// </summary>
internal static class SlotObligation
{
    /// <summary>
    /// An integer slot's ADR-0009 width obligation can only be recorded against
    /// a whole-number term; every other sort family carries no width obligation
    /// to lose. The truth table is dogfooded policy
    /// (<c>SmtEncodingPolicy.CanCarrySlotObligation</c>) — this adapter only
    /// translates the slot's type name and the term's Z3 sort into its
    /// vocabulary.
    /// </summary>
    public static bool CanCarry(Expr written, string slotBaseTypeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.CanCarrySlotObligation(
            SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slotBaseTypeName),
            written is IntExpr);
}
