using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The cases of a union in the order written (#1241, D8, D8a): the types its
/// parentheses list, then its inline cases. A type case (<c>Card</c> in
/// <c>union Payment(Card, Invoice)</c>) stands in the union's variant domain
/// as a variant of its case name with no payload fields of its own, so
/// exhaustiveness, reachability and the redundant-arm rule read it as they
/// read a variant; the value it holds is a value of its type
/// (<see cref="TypeOf"/>), and a pattern destructures it through that type's
/// fields. The stand-in is one instance per declaration, so the type it
/// holds is read off the instance rather than looked up by name.
/// </summary>
internal static class UnionCases
{
    private static readonly ConditionalWeakTable<UnionDecl, IReadOnlyList<UnionVariant>> CasesOf = new();
    private static readonly ConditionalWeakTable<UnionVariant, TypeRef> TypeCases = new();

    /// <summary>Every case of <paramref name="union"/>: a stand-in variant
    /// for each type case, then the inline cases.</summary>
    public static IReadOnlyList<UnionVariant> Of(UnionDecl union) =>
        union.TypeCases.Count == 0 ? union.Variants : CasesOf.GetValue(union, Build);

    /// <summary>The type a case holds, where <paramref name="variant"/> is
    /// the stand-in of a type case; null for an inline case.</summary>
    public static TypeRef? TypeOf(UnionVariant variant) =>
        TypeCases.TryGetValue(variant, out var type) ? type : null;

    private static IReadOnlyList<UnionVariant> Build(UnionDecl union)
    {
        var cases = new List<UnionVariant>(union.TypeCases.Count + union.Variants.Count);
        foreach (var type in union.TypeCases)
        {
            var standIn = new UnionVariant(NameOf(type), [], null, type.Location);
            TypeCases.Add(standIn, type);
            cases.Add(standIn);
        }
        cases.AddRange(union.Variants);
        return cases;
    }

    /// <summary>
    /// The name a type case is matched and tagged by: the type as written,
    /// less a module qualifier (<c>Lib.Card</c> is the case <c>Card</c>), with
    /// its type arguments (<c>List&lt;Money&gt;</c>). A pattern names the case
    /// by the same spelling, and the wire form's tag is this name.
    /// </summary>
    public static string NameOf(TypeRef type)
    {
        var name = type.Name.Split('.')[^1];
        return type.TypeArgs.Count == 0
            ? name
            : $"{name}<{string.Join(", ", type.TypeArgs.Select(NameOf))}>";
    }

    /// <summary>The type case named <paramref name="caseName"/> of
    /// <paramref name="union"/>, or null where it lists none.</summary>
    public static TypeRef? TypeCaseNamed(UnionDecl union, string caseName) =>
        union.TypeCases.FirstOrDefault(type => string.Equals(NameOf(type), caseName, StringComparison.Ordinal));

    /// <summary>Whether <paramref name="union"/> lists a type among its
    /// cases, so it emits as a wrapper rather than a record hierarchy (D7).</summary>
    public static bool HasTypeCases(UnionDecl union) => union.TypeCases.Count > 0;
}
