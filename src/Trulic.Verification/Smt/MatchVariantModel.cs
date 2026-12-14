using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

internal sealed class MatchVariantModel
{
    private readonly ModuleAnalysis _analysis;
    private readonly BoundModule? _hir;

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

    public IReadOnlyList<BoundCheck> TypeCaseAliasChecks(string unionName, string caseName, BoundModule? hir = null)
    {
        if (CaseType(unionName, caseName) is not { } caseType)
            return Array.Empty<BoundCheck>();
        var checks = _analysis.AliasChecksOf(caseType);
        var bound = hir ?? _hir;
        return bound is not null
            ? bound.Checks(checks)
            : [.. checks.Select(c => new BoundCheck(c, c.Label, new UnboundHir(null).Expression(c.Condition), new UnboundHir(null).Expression(c.RejectsExpr), c.Because))];
    }

    public IReadOnlyList<BoundCheck> PayloadAliasChecks(
        string unionName, string variantName, string fieldName, BoundModule? hir = null)
    {
        if (_analysis.VariantNamedFieldTypeRef(unionName, variantName, fieldName) is not { } declared)
            return Array.Empty<BoundCheck>();
        var checks = _analysis.AliasChecksOf(declared);
        var bound = hir ?? _hir;
        return bound is not null
            ? bound.Checks(checks)
            : [.. checks.Select(c => new BoundCheck(c, c.Label, new UnboundHir(null).Expression(c.Condition), new UnboundHir(null).Expression(c.RejectsExpr), c.Because))];
    }
}
