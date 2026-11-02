using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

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
/// owner, so an extern's injected <c>Unexpected</c> is in it. That matters because the encoder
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
    /// <remarks>The declared type is read in the module that declares the
    /// union, alias hop by alias hop (#1276), not by its name here.</remarks>
    public string? PayloadBaseType(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
            ? _analysis.BaseTypeName(declared)
            : null;

    /// <summary>
    /// Why a payload field's value would misread in this module, or null
    /// (<see cref="ModuleAnalysis.InputReadRefusal"/>, #1276): the value is
    /// tagged with its base's bare name, and a base of another module that
    /// this module's name gives to a declaration that does not read alike
    /// would read that declaration.
    /// </summary>
    public string? PayloadReadRefusal(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
        && _analysis.BindType(declared) is { } bound
            ? _analysis.InputReadRefusal(bound)
            : null;

    /// <summary>The same question for the value a type case holds.</summary>
    public string? TypeCaseReadRefusal(string unionName, string caseName) =>
        CaseType(unionName, caseName) is { } caseType ? _analysis.InputReadRefusal(caseType) : null;

    private BoundType? CaseType(string unionName, string caseName) =>
        _analysis.BindType(TypeRef.Simple(unionName)) is { } union
        && _analysis.VariantDomainOf(union, _analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
            ? _analysis.CaseTypeOf(union, caseName, _analysis.VariantInjectionScope())
            : null;

    /// <summary>
    /// Whether a payload field is declared at a type parameter of its union
    /// (<c>Fill(Value: T)</c>), which has no sort of its own here (#744).
    /// </summary>
    public bool PayloadFieldIsTypeParameter(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
        && _analysis.IsTypeParameter(declared);

    /// <summary>
    /// The alias-collapsed base type a type case holds (#1241, D8): <c>Card</c>
    /// for the case <c>Card</c> of <c>union Payment(Card, Invoice)</c>. Null
    /// for an inline case, a case the union does not declare, or a union the
    /// binder cannot pin. The type is read in the module that declares the
    /// union, as the typing pass reads it.
    /// </summary>
    public string? TypeCaseBaseType(string unionName, string caseName) =>
        _analysis.BindType(TypeRef.Simple(unionName)) is { } union
        && _analysis.VariantDomainOf(union, _analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
        && _analysis.CaseTypeOf(union, caseName, _analysis.VariantInjectionScope()) is { } caseType
            ? _analysis.BaseTypeName(caseType.Type)
            : null;

    /// <summary>
    /// The <c>check</c> clauses the alias chain of the type a type case holds
    /// carries (#1241): <c>value &gt; 0</c> for the case <c>Positive</c> of
    /// <c>union Only(Positive)</c>. Empty for an inline case, a type that is
    /// no refined alias, or a union the binder cannot pin. Read from the
    /// declared case type, not the collapsed one, as for a payload field,
    /// along its bound chain (<see cref="ModuleAnalysis.BoundAliasChecks(BoundType)"/>,
    /// #1276); null when those checks do not read in this module.
    /// </summary>
    public IReadOnlyList<CheckClause>? TypeCaseAliasChecks(string unionName, string caseName) =>
        CaseType(unionName, caseName) is { } caseType
            ? _analysis.BoundAliasChecks(caseType)
            : Array.Empty<CheckClause>();

    /// <summary>
    /// The <c>check</c> clauses a payload field's alias chain carries, or an
    /// empty list when it is not a refined alias.
    /// </summary>
    /// <remarks>
    /// Read from the DECLARED type name, not the collapsed one: the refinement
    /// lives on the alias, and collapsing to <c>Integer</c> first loses it. A
    /// payload of type <c>Positive</c> then ranges over every integer, and a
    /// check that excludes every positive value reports its type INHABITED —
    /// the same loss <c>MemberAliasChecks</c> closes for a field (#946).
    /// The chain is the bound one, read where the union declares the field
    /// (<see cref="ModuleAnalysis.BoundAliasChecks(TypeRef)"/>, #1276, review
    /// B11): a local alias named like a hop is never assumed in its place.
    /// Null when those checks do not read in this module, and the read
    /// refuses.
    /// </remarks>
    public IReadOnlyList<CheckClause>? PayloadAliasChecks(
        string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
            ? _analysis.BoundAliasChecks(declared)
            : Array.Empty<CheckClause>();
}
