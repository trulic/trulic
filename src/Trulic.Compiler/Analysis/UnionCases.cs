using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class UnionCases
{
    private static readonly ConditionalWeakTable<UnionDecl, IReadOnlyList<UnionVariant>> CasesOf = new();
    private static readonly ConditionalWeakTable<UnionVariant, TypeRef> TypeCases = new();

    public static IReadOnlyList<UnionVariant> Of(UnionDecl union) =>
        union.TypeCases.Count == 0 ? union.Variants : CasesOf.GetValue(union, Build);

    /// <summary>The names of the cases <see cref="Of(UnionDecl)"/> gives for the union written as
    /// <paramref name="union"/>: its type cases first, then its variants.</summary>
    public static IReadOnlyList<string> NamesOf(Syntax.Views.UnionDeclarationSyntax union) =>
        [.. union.TypeCases.Select(type => NameOf(TypeName.Of(type))), .. union.Variants.Select(variant => variant.Name ?? "")];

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

    public static string NameOf(TypeRef type) => NameOf(TypeName.Of(type));

    /// <summary>The name of the case a type spelled <paramref name="type"/> is: its spelling with the qualifier left
    /// off the head and off each argument.</summary>
    public static string NameOf(TypeName type)
    {
        var name = type.Head.Split('.')[^1];
        return type.Arguments.Count == 0
            ? name
            : $"{name}<{string.Join(", ", type.Arguments.Select(NameOf))}>";
    }

    public static bool Spells(TypeRef declared, string spelled, IReadOnlyCollection<string> typeParameters)
    {
        var position = 0;
        return ParseSpelling(spelled, ref position) is { } tree
               && position == spelled.Length
               && Fits(declared, tree, typeParameters, new Dictionary<string, string>(StringComparer.Ordinal));
    }

    private sealed record Spelling(string Name, IReadOnlyList<Spelling> Arguments)
    {
        public override string ToString() =>
            Arguments.Count == 0 ? Name : $"{Name}<{string.Join(", ", Arguments)}>";
    }

    private static Spelling? ParseSpelling(string text, ref int position)
    {
        var start = position;
        while (position < text.Length && text[position] is not ('<' or '>' or ','))
            position++;
        var name = text[start..position].Trim();
        if (name.Length == 0)
            return null;
        var arguments = new List<Spelling>();
        if (position < text.Length && text[position] == '<')
        {
            do
            {
                position++;
                if (ParseSpelling(text, ref position) is not { } argument)
                    return null;
                arguments.Add(argument);
            }
            while (position < text.Length && text[position] == ',');
            if (position >= text.Length || text[position] != '>')
                return null;
            position++;
        }
        return new Spelling(name, arguments);
    }

    private static bool Fits(
        TypeRef declared, Spelling spelled, IReadOnlyCollection<string> typeParameters, Dictionary<string, string> bound)
    {
        if (declared.TypeArgs.Count == 0 && typeParameters.Contains(declared.Name))
        {
            var text = spelled.ToString();
            if (bound.TryGetValue(declared.Name, out var earlier))
                return string.Equals(earlier, text, StringComparison.Ordinal);
            bound[declared.Name] = text;
            return true;
        }
        if (!string.Equals(declared.Name.Split('.')[^1], spelled.Name, StringComparison.Ordinal)
            || declared.TypeArgs.Count != spelled.Arguments.Count)
            return false;
        for (var i = 0; i < declared.TypeArgs.Count; i++)
            if (!Fits(declared.TypeArgs[i], spelled.Arguments[i], typeParameters, bound))
                return false;
        return true;
    }

}
