using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Whether a term can carry the obligations of the declared slot it is bound
/// into (#838). The encoder states this rule once, for every slot it binds, and
/// refuses where it cannot record the slot's side-conditions rather than
/// discharging past them (ADR-0009). All four binding sites read it, and the
/// two that bind a WRITTEN term — the assertion tuple input and the callee
/// argument — are the two that can answer no.
/// </summary>
internal static class SlotObligation
{
    /// <summary>
    /// The question is the narrowing one: is the written value's numeric class
    /// wider than the slot's declared type? A slot whose type is an integer one
    /// carries an ADR-0009 runtime-width obligation, and that obligation exists
    /// only on a whole-number value. A wider value written there — which is
    /// what a plain <c>/</c> produces, since Trulic division never truncates —
    /// records no width, so every downstream <c>+</c>/<c>-</c>/<c>*</c> raises
    /// no overflow obligation and the proof discharges a false <c>Verified</c>.
    /// The converse is not a narrowing: a whole number is usable where a
    /// <c>Decimal</c> is required, loses nothing, and stays silent.
    /// <para>
    /// The slot side is read from the encoding policy's sort family rather than
    /// a list of type names, so a name the policy later places on the integer
    /// family inherits the rule without a further edit here. That is also the
    /// predicate <see cref="SmtExprEncoder.SeedIntWidth"/> and the arithmetic
    /// tracker already key on, so all three agree by construction; a name list
    /// would be a second question that can drift from theirs.
    /// </para>
    /// <para>
    /// The WRITTEN side is deliberately not named. Nothing here can name it:
    /// <c>Decimal</c> and <c>Money</c> share one Z3 sort, so a type read back
    /// off the term is a guess wrong for one of them, and the term that reaches
    /// this rule is a division, which
    /// <c>ExpressionTypes.ResolveDeclaredType</c> leaves untyped by design. The
    /// refusal says what holds in every case instead.
    /// </para>
    /// </summary>
    public static bool CanCarry(Expr written, string slotBaseTypeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slotBaseTypeName)
            is not SmtEncodingPolicy.SmtSort.Variants.IntSort
        || written is IntExpr;
}
