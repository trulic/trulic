using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal static class TypeUnionAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(BoundModule bound)
    {
        var analysis = bound.Analysis;
        foreach (var union in bound.DeclarationsOf<BoundUnionDecl>())
        {
            if (union.TypeCases.Length == 0)
                continue;
            var parameters = new HashSet<string>(union.TypeParameters, StringComparer.Ordinal);
            var seen = new List<(string Name, BoundTypeRef Type, BoundType? Bound)>();
            foreach (var boundCase in union.TypeCases)
            {
                var name = boundCase.CaseName;
                if (boundCase.Arity == 0 && parameters.Contains(boundCase.Head))
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.TypeParameterUnionCase,
                        $"`{boundCase.Head}` is a type parameter of `{union.Name}`, and an instantiation could make it any "
                        + $"other case, so the cases would no longer be told apart. List a type, or a container over "
                        + $"`{boundCase.Head}` such as `List<{boundCase.Head}>`.",
                        DiagnosticSeverity.Error,
                        boundCase.Location);
                    continue;
                }
                var caseType = boundCase.Type;
                if (Overlap(name, boundCase, caseType, seen, parameters, bound, analysis) is { } earlier)
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UnionCaseOverlap,
                        earlier,
                        DiagnosticSeverity.Error,
                        boundCase.Location);
                    continue;
                }
                seen.Add((name, boundCase, caseType));
            }
            foreach (var variant in union.Variants)
            {
                if (ReservedMemberNames.WrapperMemberNames.Contains(variant.Name)
                    && !(variant.Fields.Length > 0 && ReservedMemberNames.WrapperMethodNames.Contains(variant.Name)))
                    yield return new Diagnostic(
                        DiagnosticCodes.HostMemberName,
                        $"union `{union.Name}` lists types as its cases, so it emits as a struct with a member "
                        + $"`{variant.Name}`, and the inline case `{variant.Name}` would sit beside it. Rename the inline case.",
                        DiagnosticSeverity.Error,
                        variant.Location);
                if (seen.FirstOrDefault(c => string.Equals(c.Name, variant.Name, StringComparison.Ordinal)) is { Type: not null } clash)
                    yield return new Diagnostic(
                        DiagnosticCodes.UnionCaseOverlap,
                        $"union `{union.Name}` lists the type `{clash.Name}` as a case and declares an inline case "
                        + $"`{variant.Name}` beside it: a pattern `{variant.Name}` could name either. Rename the inline case.",
                        DiagnosticSeverity.Error,
                        variant.Location);
            }
        }
        foreach (var diagnostic in ImplementersOfTwoCases(bound, analysis))
            yield return diagnostic;
    }

    private static string? Overlap(
        string name, BoundTypeRef type, BoundType? bound,
        List<(string Name, BoundTypeRef Type, BoundType? Bound)> earlier,
        HashSet<string> parameters,
        BoundModule module,
        ModuleAnalysis analysis)
    {
        foreach (var other in earlier)
        {
            if (string.Equals(other.Name, name, StringComparison.Ordinal)
                || bound is not null && other.Bound is not null && ModuleAnalysis.SameType(bound, other.Bound))
                return $"the case `{name}` is listed twice: a value of it would fit both. List each type once.";
            if (Unify(type, other.Type, parameters))
                return $"an instantiation could make `{other.Name}` and `{name}` one type, so a value of it would "
                    + "fill two cases. List cases no instantiation can make equal.";
            if (bound is null || other.Bound is null)
                continue;
            var (declaration, otherDeclaration) = (analysis.DeclarationOf(bound), analysis.DeclarationOf(other.Bound));
            if (TraitOf(declaration) is { } trait && Declares(otherDeclaration, trait, analysis))
                return Subtype(other.Name, name);
            if (TraitOf(otherDeclaration) is { } otherTrait && Declares(declaration, otherTrait, analysis))
                return Subtype(name, other.Name);
            if (TraitOf(declaration) is { } second && TraitOf(otherDeclaration) is { } first
                && Implementers(analysis)
                    .FirstOrDefault(entry => Sees(module, entry.Holder.Module.Name)
                        && Declares(entry.Holder, first, analysis) && Declares(entry.Holder, second, analysis))
                    is { Holder: { } both, Name: var bothName })
                return $"`{Spelled(both.Module, bothName, module.Name)}` declares both `{other.Name}` and `{name}`, so a value of it would "
                    + "fill two cases, and the case it is held by could not be told from the value. List one of the two traits.";
        }
        return null;
    }

    private static string Subtype(string subtype, string trait) =>
        $"`{subtype}` declares the trait `{trait}`, so a value of `{subtype}` is also a `{trait}` and would fill "
        + "both cases, and the case it is held by could not be told from the value. List one of them.";

    private static IEnumerable<Diagnostic> ImplementersOfTwoCases(BoundModule module, ModuleAnalysis analysis)
    {
        var holders = module.DeclarationsOf<BoundRecordDecl>()
            .Where(record => record.Traits.Length >= 2)
            .ToList();
        if (holders.Count == 0)
            yield break;
        foreach (var owner in analysis.VisibleModules)
        {
            if (Sees(owner, module.Name) || VariantDomains.TryModuleSyntax(owner) is not { } ownerSyntax)
                continue;
            foreach (var union in ownerSyntax.Declarations.OfType<UnionDeclarationSyntax>())
            {
                var traitCases = union.TypeCases
                    .Select(typeCase => (Case: typeCase, Trait: analysis.BindTypeIn(typeCase, owner.Name) is { } bound
                        ? TraitOf(analysis.DeclarationOf(bound))
                        : null))
                    .Where(entry => entry.Trait is not null)
                    .ToList();
                if (traitCases.Count < 2)
                    continue;
                foreach (var holder in holders)
                {
                    BoundTypeRef? first = null;
                    foreach (var written in holder.Traits)
                    {
                        if ((written.Type ?? written.BindIn(analysis, module.Name)) is not { } bound
                            || TraitOf(analysis.DeclarationOf(bound)) is not { } trait
                            || !traitCases.Any(entry => Equals(entry.Trait, trait)))
                            continue;
                        if (first is null)
                        {
                            first = written;
                            continue;
                        }
                        yield return new Diagnostic(
                            DiagnosticCodes.UnionCaseOverlap,
                            $"union `{owner.Name}.{union.Name}` lists `{first.CaseName}` and "
                            + $"`{written.CaseName}` as two cases, and `{holder.Name}` declares both, so a "
                            + $"value of `{holder.Name}` would fill both cases, and the case it is held by could not be "
                            + $"told from the value. Declare one of the two traits, or list one of them in `{union.Name}`.",
                            DiagnosticSeverity.Error,
                            written.Location);
                        break;
                    }
                }
            }
        }
    }

    private static bool Sees(BoundModule owner, string otherName) =>
        string.Equals(owner.Name, otherName, StringComparison.Ordinal)
        || owner.Imports.Any(import => string.Equals(import.Module, otherName, StringComparison.Ordinal));

    private static bool Sees(ModuleDecl owner, string otherName) =>
        string.Equals(owner.Name, otherName, StringComparison.Ordinal)
        || (VariantDomains.TryModuleSyntax(owner) is { } syntax
            && syntax.Imports.Any(import => string.Equals(import.ModulePath, otherName, StringComparison.Ordinal)));

    private static TraitDeclarationSyntax? TraitOf(BoundTypeDeclaration? declaration) =>
        declaration?.Declaration as TraitDeclarationSyntax;

    private static bool Declares(BoundTypeDeclaration? holder, TraitDeclarationSyntax trait, ModuleAnalysis analysis)
    {
        var traits = holder?.Declaration is RecordDeclarationSyntax record ? record.TraitImpls : null;
        return traits is not null && traits.Any(written =>
            analysis.BindTypeIn(written, holder!.Module.Name) is { } bound
            && Equals(TraitOf(analysis.DeclarationOf(bound)), trait));
    }

    private static IEnumerable<(BoundTypeDeclaration Holder, string Name)> Implementers(ModuleAnalysis analysis)
    {
        foreach (var owner in analysis.VisibleModules)
        {
            if (VariantDomains.TryModuleSyntax(owner) is not { } ownerSyntax)
                continue;
            foreach (var declaration in ownerSyntax.Declarations)
            {
                if (declaration is RecordDeclarationSyntax { Name: { } name } record)
                    yield return (new BoundTypeDeclaration(owner, record, record.TypeParams.Count), name);
            }
        }
    }

    private static string Spelled(ModuleDecl owner, string name, string moduleName) =>
        string.Equals(owner.Name, moduleName, StringComparison.Ordinal) ? name : $"{owner.Name}.{name}";

    private static bool Unify(BoundTypeRef left, BoundTypeRef right, HashSet<string> parameters) =>
        Unify(left, right, parameters, new Dictionary<string, BoundTypeRef>(StringComparer.Ordinal));

    private static bool Unify(BoundTypeRef left, BoundTypeRef right, HashSet<string> parameters, Dictionary<string, BoundTypeRef> bound)
    {
        left = Resolve(left, parameters, bound);
        right = Resolve(right, parameters, bound);
        var leftParameter = IsParameter(left, parameters);
        var rightParameter = IsParameter(right, parameters);
        if (leftParameter && rightParameter && string.Equals(left.Head, right.Head, StringComparison.Ordinal))
            return true;
        if (leftParameter)
            return Bind(left.Head, right, parameters, bound);
        if (rightParameter)
            return Bind(right.Head, left, parameters, bound);
        if (!string.Equals(left.Head, right.Head, StringComparison.Ordinal) || left.Arity != right.Arity)
            return false;
        var leftArgs = left.Arguments;
        var rightArgs = right.Arguments;
        for (var i = 0; i < leftArgs.Length; i++)
            if (!Unify(leftArgs[i], rightArgs[i], parameters, bound))
                return false;
        return true;
    }

    private static bool IsParameter(BoundTypeRef type, HashSet<string> parameters) =>
        type.Arity == 0 && parameters.Contains(type.Head);

    private static BoundTypeRef Resolve(BoundTypeRef type, HashSet<string> parameters, Dictionary<string, BoundTypeRef> bound)
    {
        while (IsParameter(type, parameters) && bound.TryGetValue(type.Head, out var next))
            type = next;
        return type;
    }

    private static bool Bind(string parameter, BoundTypeRef type, HashSet<string> parameters, Dictionary<string, BoundTypeRef> bound)
    {
        if (Occurs(parameter, type, parameters, bound))
            return false;
        bound[parameter] = type;
        return true;
    }

    private static bool Occurs(string parameter, BoundTypeRef type, HashSet<string> parameters, Dictionary<string, BoundTypeRef> bound)
    {
        type = Resolve(type, parameters, bound);
        return IsParameter(type, parameters)
            ? string.Equals(type.Head, parameter, StringComparison.Ordinal)
            : type.Arguments.Any(argument => Occurs(parameter, argument, parameters, bound));
    }
}
