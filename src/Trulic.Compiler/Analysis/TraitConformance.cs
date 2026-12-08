using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class TraitConformance
{
    public static TraitDecl? TraitOf(BoundType slot, ModuleAnalysis analysis) =>
        analysis.ResolvedDeclarationOf(slot)?.Declaration as TraitDecl;

    public static bool Declares(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        TraitOf(slot, analysis) is { } trait
        && analysis.ResolvedDeclarationOf(value)?.Declaration is ShapeDecl or EntityDecl
        && UndeclaredBy(value, trait, analysis) is null;

    public sealed record Undeclared(string Name, string? KindWithoutTraits);

    public static Undeclared? UndeclaredBy(BoundType value, TraitDecl trait, ModuleAnalysis analysis)
    {
        var (name, declared, kind) = analysis.ResolvedDeclarationOf(value)?.Declaration switch
        {
            ShapeDecl shape => (shape.Name, shape.TraitImpls, null),
            EntityDecl entity => (entity.Name, entity.TraitImpls, null),
            UnionDecl union => (union.Name, [], "union"),
            EnumDecl e => (e.Name, [], "enum"),
            ErrorDecl error => (error.Name, [], "error"),
            _ => ((string?)null, (IReadOnlyList<TypeRef>)[], (string?)null),
        };
        return name is null || declared.Any(impl => Names(impl, trait, analysis)) ? null : new Undeclared(name, kind);
    }

    private static bool Names(TypeRef impl, TraitDecl trait, ModuleAnalysis analysis) =>
        analysis.BindType(impl) is { } bound
            ? ReferenceEquals(analysis.ResolvedDeclarationOf(bound)?.Declaration, trait)
            : string.Equals(impl.Name, trait.Name, System.StringComparison.Ordinal);
}
