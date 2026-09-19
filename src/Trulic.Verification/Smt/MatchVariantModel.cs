using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;

namespace Trulic.Verification.Smt;

/// <summary>
/// The variant facts <see cref="SmtExprEncoder"/> needs to encode a
/// <c>match</c>, read from the binder rather than re-derived.
/// </summary>
/// <remarks>
/// <para>The same shape as <see cref="DeclaredEqualityModel"/>: a thin adapter
/// over <see cref="ModuleAnalysis"/> so the encoder asks one narrow question
/// instead of holding the analysis and being able to ask any. Two questions
/// live here — which variants a union HAS, and what type a payload field
/// carries — and the binder owns both answers.</para>
/// <para><b>The variant list is the EFFECTIVE one.</b>
/// <see cref="ModuleAnalysis.EffectiveVariantsOf"/> reads the variant-domain
/// owner, so an extern's injected <c>Unexpected</c> and a transition
/// rejection's <c>InvalidState</c> are in it. That matters because the encoder
/// turns the list into an exhaustiveness axiom: a list one variant short
/// asserts the subject is not that variant, which excludes a value the type
/// has. A union the binder cannot pin answers null and the encoder refuses.</para>
/// </remarks>
internal sealed class MatchVariantModel
{
    private readonly ModuleAnalysis _analysis;

    public MatchVariantModel(ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        _analysis = analysis;
    }

    /// <summary>
    /// The effective variants of <paramref name="unionName"/>, in domain order,
    /// or null when no visible declaration owns the name or two same-named ones
    /// disagree about it.
    /// </summary>
    public IReadOnlyList<EffectiveVariant>? VariantsOf(string unionName) =>
        _analysis.EffectiveVariantsOf(unionName);

    /// <summary>
    /// The alias-collapsed base type of a payload field, or null when the
    /// binder cannot type it — a poisoned key, or a field the variant has no
    /// declaration for.
    /// </summary>
    public string? PayloadBaseType(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeName(unionName, variantName, fieldName) is { } declared
            ? _analysis.ResolveBaseTypeName(declared)
            : null;
}
