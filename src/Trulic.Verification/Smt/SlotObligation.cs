using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Whether a term can carry the obligations of the declared slot it is bound
/// into (#838). The encoder states this rule once, for every slot it binds
/// (ADR-0029); all four binding sites read it, and the two that bind a WRITTEN
/// term — the assertion tuple input and the callee argument — are the two that
/// can answer no.
/// </summary>
internal static class SlotObligation
{
    /// <summary>
    /// The question is the narrowing one: is the written value's numeric class
    /// wider than the slot's declared type? A slot whose type is an integer one
    /// carries an ADR-0009 runtime-width obligation, and that obligation exists
    /// only on a whole-number value. A <c>Decimal</c> written there — which is
    /// what a plain <c>/</c> produces, since Trulic division never truncates —
    /// records no width, so every downstream <c>+</c>/<c>-</c>/<c>*</c> raises
    /// no overflow obligation and the proof discharges a false <c>Verified</c>.
    /// The converse is not a narrowing: an integer value is usable where a
    /// <c>Decimal</c> is required, loses nothing, and stays silent.
    /// <para>
    /// The slot side is read from the encoding policy's sort family rather than
    /// a list of type names, so a name the policy later places on the integer
    /// family inherits the rule without a further edit here. That is also the
    /// predicate <see cref="SmtExprEncoder.SeedIntWidth"/> and the arithmetic
    /// tracker already key on, so all three agree by construction; a name list
    /// would be a second question that can drift from theirs.
    /// </para>
    /// </summary>
    public static bool CanCarry(Expr written, string slotBaseTypeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slotBaseTypeName)
            is not SmtEncodingPolicy.SmtSort.Variants.IntSort
        || written is IntExpr;

    /// <summary>
    /// The written value's type in Trulic vocabulary, never the Z3 sort behind
    /// it. Only the <c>Decimal</c> case is reachable from a program that passes
    /// <c>compile check</c>; the fallback keeps the message true if another
    /// value ever arrives.
    /// </summary>
    public static string WrittenDescription(Expr written) =>
        written is RealExpr ? "a `Decimal` value" : "a value of another type";
}
