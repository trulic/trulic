using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Whether a written term can carry the obligations of the declared slot it is
/// bound into (#838). The encoder states this rule once, for every slot it
/// binds (ADR-0029); its four binding sites — forall binding, function
/// parameter, assertion tuple input, callee argument — all read it.
/// </summary>
internal static class SlotObligation
{
    /// <summary>
    /// A slot on the <c>IntSort</c> family carries an ADR-0009 runtime-width
    /// obligation, and that obligation exists only on an integer-sorted term:
    /// a <c>Real</c> term bound there records no width, so every downstream
    /// <c>+</c>/<c>-</c>/<c>*</c> raises no overflow obligation and the proof
    /// discharges a false <c>Verified</c>. Every other family carries no width
    /// obligation, so an integer term widening into a <c>Decimal</c> slot loses
    /// nothing and stays silent.
    /// <para>
    /// Keyed on the slot's sort FAMILY rather than a list of type names, so a
    /// name the encoding policy later places on <c>IntSort</c> inherits the
    /// rule without a further edit here. That is the same predicate
    /// <see cref="SmtExprEncoder.SeedIntWidth"/> and the arithmetic tracker
    /// already key on, so all three agree by construction; a name list would
    /// be a second question that can drift from theirs.
    /// </para>
    /// </summary>
    public static bool CanCarry(Expr written, string slotBaseTypeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slotBaseTypeName)
            is not SmtEncodingPolicy.SmtSort.Variants.IntSort
        || written is IntExpr;
}
