using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Declared conformance to a trait (§3.8.2, #698): a type conforms only by
/// naming the trait in its <c>:</c> list, never by carrying its members. The
/// emitter lowers a trait to a nominal interface that only a declaring type
/// implements, so the analyzer's slot owner and the emitter ask the same
/// question here.
/// </summary>
internal static class TraitConformance
{
    /// <summary>The trait a slot's type resolves to, or null.</summary>
    public static TraitDecl? TraitOf(BoundType slot, ModuleAnalysis analysis) =>
        analysis.ResolvedDeclarationOf(slot)?.Declaration as TraitDecl;

    /// <summary>Whether <paramref name="value"/> is a shape or an entity that
    /// declares the trait <paramref name="slot"/> resolves to: the host
    /// converts it to the trait's interface implicitly.</summary>
    public static bool Declares(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        TraitOf(slot, analysis) is { } trait
        && analysis.ResolvedDeclarationOf(value)?.Declaration is ShapeDecl or EntityDecl
        && UndeclaredBy(value, trait, analysis) is null;

    /// <summary>A declaration that does not conform to a trait: its name,
    /// and its kind when that kind has no <c>:</c> list to name a trait in
    /// (a union, an enum or an error), else null.</summary>
    public sealed record Undeclared(string Name, string? KindWithoutTraits);

    /// <summary>
    /// The declaration a value's type resolves to when that declaration does
    /// not conform to <paramref name="trait"/>: a shape or an entity that does
    /// not name it, or a union, enum or error, which declare no traits. Null
    /// when the type conforms, is the trait or another trait, or is no
    /// declaration (a built-in or a type parameter).
    /// </summary>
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

    /// <summary>A conformance entry that names the trait: the entry is bound
    /// in the module that writes it, so a same-named trait of another module
    /// is not this one.</summary>
    private static bool Names(TypeRef impl, TraitDecl trait, ModuleAnalysis analysis) =>
        analysis.BindType(impl) is { } bound
            ? ReferenceEquals(analysis.ResolvedDeclarationOf(bound)?.Declaration, trait)
            : string.Equals(impl.Name, trait.Name, System.StringComparison.Ordinal);
}
