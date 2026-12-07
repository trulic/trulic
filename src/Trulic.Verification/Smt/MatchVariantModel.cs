using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

internal sealed class MatchVariantModel
{
    private readonly ModuleAnalysis _analysis;

    public MatchVariantModel(ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        _analysis = analysis;
    }

    public IReadOnlyList<EffectiveVariant>? VariantsOf(string unionName) =>
        _analysis.EffectiveVariantsOf(unionName);

    public string? PayloadBaseType(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
            ? _analysis.BaseTypeName(declared)
            : null;

    public string? PayloadReadRefusal(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
        && _analysis.BindType(declared) is { } bound
            ? _analysis.InputReadRefusal(bound)
            : null;

    public string? TypeCaseReadRefusal(string unionName, string caseName) =>
        CaseType(unionName, caseName) is { } caseType ? _analysis.InputReadRefusal(caseType) : null;

    private BoundType? CaseType(string unionName, string caseName) =>
        _analysis.BindType(TypeRef.Simple(unionName)) is { } union
        && _analysis.VariantDomainOf(union, _analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
            ? _analysis.CaseTypeOf(union, caseName, _analysis.VariantInjectionScope())
            : null;

    public bool PayloadFieldIsTypeParameter(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
        && _analysis.IsTypeParameter(declared);

    public string? TypeCaseBaseType(string unionName, string caseName) =>
        _analysis.BindType(TypeRef.Simple(unionName)) is { } union
        && _analysis.VariantDomainOf(union, _analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
        && _analysis.CaseTypeOf(union, caseName, _analysis.VariantInjectionScope()) is { } caseType
            ? _analysis.BaseTypeName(caseType.Type)
            : null;

    public IReadOnlyList<CheckClause> TypeCaseAliasChecks(string unionName, string caseName) =>
        CaseType(unionName, caseName) is { } caseType
            ? _analysis.AliasChecksOf(caseType)
            : Array.Empty<CheckClause>();

    public IReadOnlyList<CheckClause> PayloadAliasChecks(
        string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
            ? _analysis.AliasChecksOf(declared)
            : Array.Empty<CheckClause>();
}
