using System;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// Trulic → SMT sort mapping per #268.
///
/// <list type="bullet">
///   <item><c>Integer</c> → Z3 <see cref="IntSort"/></item>
///   <item><c>Boolean</c> → Z3 <see cref="BoolSort"/></item>
///   <item><c>Decimal</c> → Z3 <see cref="RealSort"/></item>
///   <item><c>Money</c> → Z3 <see cref="RealSort"/> for the <c>Amount</c>
///   component. The currency tag rides on the Trulic type system (a
///   <c>MoneyValue</c> shape's <c>Currency</c> field is <c>String</c>, and
///   the existing semantic checks reject cross-currency operations) so the
///   day-one encoder can leave currency out of the SMT theory. A future
///   widening to a proper opaque <c>Currency</c> uninterpreted sort
///   (parametrising every Money value) is the natural extension when
///   adopters start writing proofs that reason about currency directly.</item>
///   <item><c>List</c> → a Z3 sequence sort over one opaque element (#729,
///   ADR-0028), so <c>length</c>, <c>take</c> and <c>drop</c> discharge. A
///   wider sort is NOT a wider equality: a sequence has a structural <c>=</c>
///   in Z3, and the policy beside this mapping still answers
///   <c>Inexpressible</c> at a sequence, so two lists are never related. See
///   <see cref="SequenceSort"/> for why the element is opaque.</item>
///   <item>Anything else (Strings, traits, shapes, entities, maps) is encoded
///   as a per-name uninterpreted sort. Properties of such values appear as
///   uninterpreted function applications. The sort's own <c>=</c> is NOT the
///   value's declared equality: an <c>==</c> between two such values is
///   expanded by <see cref="SmtExprEncoder.Equate"/> into the §3.7.5 declared
///   equality — field-wise for a shape, the identity projection for an entity
///   (#367) — and refuses where no expansion exists.</item>
/// </list>
///
/// The mapping is intentionally narrow. Widening it (constrained alias check
/// predicates assumed as preconditions, datatype encodings for unions, a
/// sequence carrying its real element type) is a follow-up enabled by this
/// contract.
/// </summary>
internal static class SmtTypeMapping
{
    /// <summary>
    /// Which sort family a type name gets is dogfooded policy
    /// (<c>SmtEncodingPolicy.SortFamily</c>); this adapter only constructs
    /// the Z3 sort for the family. Decimal-backed aliases (e.g.
    /// <c>type Rate: Decimal</c>) are resolved to their base before this
    /// call; an unresolved name lands on the uninterpreted family, and
    /// type-checking flags mis-uses elsewhere.
    /// </summary>
    public static Sort SortFor(Context ctx, string typeName) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(typeName) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => ctx.IntSort,
            SmtEncodingPolicy.SmtSort.Variants.BoolSort => ctx.BoolSort,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => ctx.RealSort,
            SmtEncodingPolicy.SmtSort.Variants.SeqSort => SequenceSort(ctx),
            _ => ctx.MkUninterpretedSort(typeName),
        };

    /// <summary>
    /// The sequence sort a <c>List</c> encodes under (#729, ADR-0028), over ONE
    /// opaque element sort.
    /// <para>
    /// The element is deliberately not the Trulic element type. This adapter is
    /// handed a type NAME, and a name has already lost its type arguments, so
    /// there is nothing here to build <c>Seq&lt;Int&gt;</c> from. That costs
    /// nothing for the claims this sort exists to discharge — <c>take</c> and
    /// <c>drop</c> reason about LENGTH and slicing, never about an element —
    /// and it cannot leak into an answer, because equality at a sequence is
    /// <c>Inexpressible</c> in the policy beside the sort family. Two lists are
    /// never related, so a shared element sort never relates them either.
    /// </para>
    /// <para>
    /// Reading an element WOULD need the real element sort. That is the change
    /// to make first if this widens.
    /// </para>
    /// </summary>
    private static SeqSort SequenceSort(Context ctx) =>
        ctx.MkSeqSort(ctx.MkUninterpretedSort("ListElement"));

    public static Expr Zero(Context ctx, Sort sort)
    {
        // Z3's Sort overloads `==` to compare by Z3 ast-id and is
        // null-safe; prefer it over `Equals` so an unexpected null
        // sort produces the InvalidOperationException below instead of
        // an NRE inside Z3's interop.
        if (sort == ctx.IntSort) return ctx.MkInt(0);
        if (sort == ctx.RealSort) return ctx.MkReal(0);
        if (sort == ctx.BoolSort) return ctx.MkFalse();
        throw new InvalidOperationException($"no canonical zero for sort {sort}");
    }
}
