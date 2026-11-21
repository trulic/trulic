using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The declaration rules of a union that lists types as its cases (#1241,
/// D8b). A value fills the case whose type is its own, else the one case it
/// converts to, and a match reads the case by the type of the value held, so
/// two cases a value could fill alike leave nothing to pick: a type listed
/// twice, a type case beside an inline case of its name, two cases an
/// instantiation of the union's parameters could make one type, and two
/// cases one of which is a subtype of the other are refused where the second
/// is listed (TRULIC2166). The subtypes are a shape or an entity beside a
/// trait it declares, and two traits that one shape or entity of the
/// compilation declares both: one in the union's module or in a module it
/// imports is reported at the union, and one in any other module at the
/// shape or entity, where the second trait is declared. A trait declares no
/// other trait, and a container is invariant on the host, so neither adds a
/// relation. An alias beside its base is no overlap: each value has its own
/// type, and that case wins (<c>union Mail(Email, String)</c>). A bare type
/// parameter is refused as a case (TRULIC2167): an instantiation could make
/// it any other case. An inline case may not take the name of a member of
/// the struct the union emits as (TRULIC2169).
/// </summary>
internal static class TypeUnionAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var union in module.Declarations.OfType<UnionDecl>())
        {
            if (union.TypeCases.Count == 0)
                continue;
            var parameters = new HashSet<string>(union.TypeParams, StringComparer.Ordinal);
            var seen = new List<(string Name, TypeRef Type, BoundType? Bound)>();
            foreach (var typeCase in union.TypeCases)
            {
                var name = UnionCases.NameOf(typeCase);
                if (typeCase.TypeArgs.Count == 0 && parameters.Contains(typeCase.Name))
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.TypeParameterUnionCase,
                        $"`{typeCase.Name}` is a type parameter of `{union.Name}`, and an instantiation could make it any "
                        + $"other case, so the cases would no longer be told apart. List a type, or a container over "
                        + $"`{typeCase.Name}` such as `List<{typeCase.Name}>`.",
                        DiagnosticSeverity.Error,
                        typeCase.Location);
                    continue;
                }
                var bound = analysis.BindType(typeCase);
                if (Overlap(name, typeCase, bound, seen, parameters, module, analysis) is { } earlier)
                {
                    yield return new Diagnostic(
                        DiagnosticCodes.UnionCaseOverlap,
                        earlier,
                        DiagnosticSeverity.Error,
                        typeCase.Location);
                    continue;
                }
                seen.Add((name, typeCase, bound));
            }
            foreach (var variant in union.Variants)
            {
                if (CodeGen.UnionEmitter.WrapperMemberNames.Contains(variant.Name)
                    && !(variant.Fields.Count > 0 && CodeGen.UnionEmitter.WrapperMethodNames.Contains(variant.Name)))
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
        foreach (var diagnostic in ImplementersOfTwoCases(module, analysis))
            yield return diagnostic;
    }

    /// <summary>Why the case <paramref name="name"/> overlaps an earlier
    /// one, or null where it overlaps none.</summary>
    private static string? Overlap(
        string name, TypeRef type, BoundType? bound,
        List<(string Name, TypeRef Type, BoundType? Bound)> earlier,
        HashSet<string> parameters,
        ModuleDecl module,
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
                    .FirstOrDefault(entry => Sees(module, entry.Holder.Module)
                        && Declares(entry.Holder, first, analysis) && Declares(entry.Holder, second, analysis))
                    is { Holder: { } both, Name: var bothName })
                return $"`{Spelled(both.Module, bothName, module)}` declares both `{other.Name}` and `{name}`, so a value of it would "
                    + "fill two cases, and the case it is held by could not be told from the value. List one of the two traits.";
        }
        return null;
    }

    private static string Subtype(string subtype, string trait) =>
        $"`{subtype}` declares the trait `{trait}`, so a value of `{subtype}` is also a `{trait}` and would fill "
        + "both cases, and the case it is held by could not be told from the value. List one of them.";

    /// <summary>
    /// A shape or entity of this module that declares two traits a union of
    /// a module it is not visible to lists as cases (#1241, D8b). That union
    /// cannot see it, so it is refused here, at the second trait it declares:
    /// a value of it would fill both cases.
    /// </summary>
    private static IEnumerable<Diagnostic> ImplementersOfTwoCases(ModuleDecl module, ModuleAnalysis analysis)
    {
        var holders = module.Declarations
            .Select(declaration => declaration switch
            {
                ShapeDecl shape => (declaration, shape.Name, Traits: shape.TraitImpls),
                EntityDecl entity => (declaration, entity.Name, Traits: entity.TraitImpls),
                _ => (declaration, Name: (string?)null, Traits: (IReadOnlyList<TypeRef>)[]),
            })
            .Where(holder => holder.Name is not null && holder.Traits.Count >= 2)
            .ToList();
        if (holders.Count == 0)
            yield break;
        foreach (var owner in analysis.VisibleModules)
        {
            if (Sees(owner, module))
                continue;
            foreach (var union in owner.Declarations.OfType<UnionDecl>())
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
                    TypeRef? first = null;
                    foreach (var written in holder.Traits)
                    {
                        if (analysis.BindTypeIn(written, module.Name) is not { } bound
                            || TraitOf(analysis.DeclarationOf(bound)) is not { } trait
                            || !traitCases.Any(entry => ReferenceEquals(entry.Trait, trait)))
                            continue;
                        if (first is null)
                        {
                            first = written;
                            continue;
                        }
                        yield return new Diagnostic(
                            DiagnosticCodes.UnionCaseOverlap,
                            $"union `{owner.Name}.{union.Name}` lists `{UnionCases.NameOf(first)}` and "
                            + $"`{UnionCases.NameOf(written)}` as two cases, and `{holder.Name}` declares both, so a "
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

    /// <summary>Whether a union declared in <paramref name="owner"/> sees
    /// the declarations of <paramref name="other"/>: its own, and those of
    /// a module it imports.</summary>
    private static bool Sees(ModuleDecl owner, ModuleDecl other) =>
        string.Equals(owner.Name, other.Name, StringComparison.Ordinal)
        || owner.Imports.Any(import => string.Equals(import.ModulePath, other.Name, StringComparison.Ordinal));

    private static TraitDecl? TraitOf(BoundTypeDeclaration? declaration) => declaration?.Declaration as TraitDecl;

    /// <summary>Whether the shape or entity <paramref name="holder"/>
    /// declares <paramref name="trait"/>. An alias over a shape is a type of
    /// its own on the host and declares nothing.</summary>
    private static bool Declares(BoundTypeDeclaration? holder, TraitDecl trait, ModuleAnalysis analysis)
    {
        var traits = holder?.Declaration switch
        {
            ShapeDecl shape => shape.TraitImpls,
            EntityDecl entity => entity.TraitImpls,
            _ => null,
        };
        return traits is not null && traits.Any(written =>
            analysis.BindTypeIn(written, holder!.Module.Name) is { } bound
            && ReferenceEquals(TraitOf(analysis.DeclarationOf(bound)), trait));
    }

    /// <summary>Every shape and entity of the compilation, with its
    /// name.</summary>
    private static IEnumerable<(BoundTypeDeclaration Holder, string Name)> Implementers(ModuleAnalysis analysis) =>
        analysis.VisibleModules.SelectMany(owner => owner.Declarations.SelectMany(declaration => declaration switch
        {
            ShapeDecl shape => new[] { (new BoundTypeDeclaration(owner, shape, shape.TypeParams.Count), shape.Name) },
            EntityDecl entity => new[] { (new BoundTypeDeclaration(owner, entity, entity.TypeParams.Count), entity.Name) },
            _ => [],
        }));

    /// <summary>A holder's name as <paramref name="module"/> writes it.</summary>
    private static string Spelled(ModuleDecl owner, string name, ModuleDecl module) =>
        string.Equals(owner.Name, module.Name, StringComparison.Ordinal) ? name : $"{owner.Name}.{name}";

    /// <summary>Whether two written types could be one type at some
    /// instantiation of the union's parameters: the two unify, with one
    /// substitution for the parameters across both (a parameter written twice
    /// stands for one type, so <c>Map&lt;T, T&gt;</c> and
    /// <c>Map&lt;Integer, String&gt;</c> are never one type), and a parameter
    /// never bound to a type that contains it (no finite type makes
    /// <c>Pair&lt;T, List&lt;T&gt;&gt;</c> and <c>Pair&lt;List&lt;U&gt;, U&gt;</c>
    /// one). Otherwise the names and arguments agree. Two equal names with no
    /// arguments agree (the <c>String</c> keys of <c>Map&lt;String, T&gt;</c>
    /// and <c>Map&lt;String, Integer&gt;</c>); two cases written alike are
    /// refused as one listed twice before this is asked.</summary>
    private static bool Unify(TypeRef left, TypeRef right, HashSet<string> parameters) =>
        Unify(left, right, parameters, new Dictionary<string, TypeRef>(StringComparer.Ordinal));

    private static bool Unify(TypeRef left, TypeRef right, HashSet<string> parameters, Dictionary<string, TypeRef> bound)
    {
        left = Resolve(left, parameters, bound);
        right = Resolve(right, parameters, bound);
        var leftParameter = IsParameter(left, parameters);
        var rightParameter = IsParameter(right, parameters);
        if (leftParameter && rightParameter && string.Equals(left.Name, right.Name, StringComparison.Ordinal))
            return true;
        if (leftParameter)
            return Bind(left.Name, right, parameters, bound);
        if (rightParameter)
            return Bind(right.Name, left, parameters, bound);
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal) || left.TypeArgs.Count != right.TypeArgs.Count)
            return false;
        for (var i = 0; i < left.TypeArgs.Count; i++)
            if (!Unify(left.TypeArgs[i], right.TypeArgs[i], parameters, bound))
                return false;
        return true;
    }

    private static bool IsParameter(TypeRef type, HashSet<string> parameters) =>
        type.TypeArgs.Count == 0 && parameters.Contains(type.Name);

    /// <summary>The type a parameter stands for under the substitution so
    /// far, followed to its end; any other type as it is.</summary>
    private static TypeRef Resolve(TypeRef type, HashSet<string> parameters, Dictionary<string, TypeRef> bound)
    {
        while (IsParameter(type, parameters) && bound.TryGetValue(type.Name, out var next))
            type = next;
        return type;
    }

    private static bool Bind(string parameter, TypeRef type, HashSet<string> parameters, Dictionary<string, TypeRef> bound)
    {
        if (Occurs(parameter, type, parameters, bound))
            return false;
        bound[parameter] = type;
        return true;
    }

    /// <summary>Whether <paramref name="parameter"/> occurs in
    /// <paramref name="type"/> under the substitution so far.</summary>
    private static bool Occurs(string parameter, TypeRef type, HashSet<string> parameters, Dictionary<string, TypeRef> bound)
    {
        type = Resolve(type, parameters, bound);
        return IsParameter(type, parameters)
            ? string.Equals(type.Name, parameter, StringComparison.Ordinal)
            : type.TypeArgs.Any(argument => Occurs(parameter, argument, parameters, bound));
    }
}
