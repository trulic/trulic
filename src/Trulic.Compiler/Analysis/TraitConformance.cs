using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class TraitConformance
{
    public static TraitDeclarationSyntax? TraitOf(BoundType slot, ModuleAnalysis analysis) =>
        analysis.ResolvedDeclarationOf(slot)?.Declaration as TraitDeclarationSyntax;

    public static bool Declares(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        TraitOf(slot, analysis) is { } trait
        && analysis.ResolvedDeclarationOf(value)?.Declaration is RecordDeclarationSyntax
        && UndeclaredBy(value, trait, analysis) is null;

    public sealed record Undeclared(string Name, string? KindWithoutTraits);

    public static Undeclared? UndeclaredBy(BoundType value, TraitDeclarationSyntax trait, ModuleAnalysis analysis)
    {
        var (name, declared, kind) = analysis.ResolvedDeclarationOf(value)?.Declaration switch
        {
            RecordDeclarationSyntax record => (record.Name, record.TraitImpls, (string?)null),
            UnionDeclarationSyntax union => (union.Name, (IReadOnlyList<TypeReferenceSyntax>)[], "union"),
            EnumDeclarationSyntax e => (e.Name, [], "enum"),
            ErrorDeclarationSyntax error => (error.Name, [], "error"),
            TraitDeclarationSyntax other when !ReferenceEquals(other, trait) => (other.Name, [], "trait"),
            _ => ((string?)null, (IReadOnlyList<TypeReferenceSyntax>)[], (string?)null),
        };
        return name is null || declared.Any(impl => Names(impl, trait, analysis)) ? null : new Undeclared(name, kind);
    }

    private static bool Names(TypeReferenceSyntax impl, TraitDeclarationSyntax trait, ModuleAnalysis analysis) =>
        analysis.BindType(impl) is { } bound
            ? ReferenceEquals(analysis.ResolvedDeclarationOf(bound)?.Declaration, trait)
            : string.Equals(impl.Name, trait.Name, System.StringComparison.Ordinal);
}
