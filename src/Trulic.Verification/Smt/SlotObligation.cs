using Trulic.Verification.Smt.Ir;

namespace Trulic.Verification.Smt;

internal static class SlotObligation
{
    public static bool CanCarry(Expr written, string slotBaseTypeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.CanCarrySlotObligation(
            SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slotBaseTypeName),
            written is IntExpr);
}
