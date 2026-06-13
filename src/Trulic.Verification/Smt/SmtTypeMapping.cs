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
///   <item>Anything else (Strings, traits, shapes, lists) is encoded as a
///   per-name uninterpreted sort. Properties of such values appear as
///   uninterpreted function applications; the SMT solver reasons about them
///   purely by structural equality, which suffices for the day-one accept
///   set (identity laws, member-access projections).</item>
/// </list>
///
/// The mapping is intentionally narrow on day one. Widening it (constrained
/// alias check predicates assumed as preconditions, datatype encodings for
/// unions, sequence theory for lists) is a follow-up enabled by this contract.
/// </summary>
internal static class SmtTypeMapping
{
    public static Sort SortFor(Context ctx, string typeName) => typeName switch
    {
        "Integer" or "Int32" or "Int64" => ctx.IntSort,
        "Boolean" => ctx.BoolSort,
        "Decimal" => ctx.RealSort,
        "Money" => ctx.RealSort,
        // Decimal-backed alias (e.g. `type Rate: Decimal`) — the alias name
        // resolves to its base under SortFor, but if the caller hasn't done
        // the resolution the safest assumption is Real, since aliases of
        // numeric primitives carry numeric semantics. Type-checking flags
        // mis-uses elsewhere.
        _ => ctx.MkUninterpretedSort(typeName),
    };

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
