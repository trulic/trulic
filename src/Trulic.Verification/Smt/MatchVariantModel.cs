using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

internal sealed class MatchVariantModel
{
    private readonly ModuleAnalysis _analysis;
    private BoundModule? _hir;

    public MatchVariantModel(ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        _analysis = analysis;
    }

    public MatchVariantModel(BoundModule hir)
    {
        ArgumentNullException.ThrowIfNull(hir);
        _hir = hir;
        _analysis = hir.Analysis;
    }

    public IReadOnlyList<EffectiveVariant>? VariantsOf(string unionName) =>
        _analysis.EffectiveVariantsOf(unionName);

    public IReadOnlyList<EffectiveVariant>? DecisionVariants(string union, BoundType? input) =>
        input is not null && _analysis.InputReadRefusal(input) is not null
            ? null
            : DecisionVariants(_analysis, union, input);

    internal static IReadOnlyList<EffectiveVariant>? DecisionVariants(ModuleAnalysis analysis, string union, BoundType? input)
    {
        var visible = analysis.EffectiveVariantsOf(union);
        if (visible is not null || input?.Identity is not BoundTypeIdentity.Declared) return visible;

        // A selective import can expose an alias while leaving the enum itself out of scope.
        return analysis.VariantDomainOf(input, analysis.VariantInjectionScope()) is { IsEnum: true } domain
            && domain.Name == union
            ? domain.EffectiveVariants.Select(v => new EffectiveVariant(v.Name, [])).ToArray()
            : null;
    }

    internal static string WitnessOwner(ModuleAnalysis analysis, string union, string declaredType) =>
        analysis.EffectiveVariantsOf(union) is null ? declaredType : union;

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
        _analysis.BindTypeNamed(unionName) is { } union
        && _analysis.VariantDomainOf(union, _analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
            ? _analysis.CaseTypeOf(union, caseName, _analysis.VariantInjectionScope())
            : null;

    public bool PayloadFieldIsTypeParameter(string unionName, string variantName, string fieldName) =>
        _analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is { } declared
        && _analysis.IsTypeParameter(declared);

    public string? TypeCaseBaseType(string unionName, string caseName) =>
        CaseType(unionName, caseName) is { } caseType
            ? _analysis.BaseTypeName(caseType)
            : null;

    private BoundModule HirOf(BoundModule? hir) => hir ?? (_hir ??= HirBinder.BindOver(_analysis.Module, _analysis));

    public IReadOnlyList<BoundCheck> TypeCaseAliasChecks(string unionName, string caseName, BoundModule? hir = null)
    {
        if (CaseType(unionName, caseName) is not { } caseType)
            return Array.Empty<BoundCheck>();
        return HirOf(hir).Checks(_analysis.AliasChecksOf(caseType));
    }

    public IReadOnlyList<BoundCheck> PayloadAliasChecks(
        string unionName, string variantName, string fieldName, BoundModule? hir = null)
    {
        if (_analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is not { } declared)
            return Array.Empty<BoundCheck>();
        return HirOf(hir).Checks(_analysis.AliasChecksOf(declared));
    }
}
