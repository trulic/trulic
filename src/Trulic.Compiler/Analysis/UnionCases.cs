using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class UnionCases
{
    private static readonly ConditionalWeakTable<UnionDeclarationSyntax, IReadOnlyList<VariantCase>> CasesOf = new();

    /// <summary>The effective cases of <paramref name="union"/>: its type cases first, then its declared variants.</summary>
    public static IReadOnlyList<VariantCase> Of(UnionDeclarationSyntax union) =>
        CasesOf.GetValue(union, Build);

    /// <summary>The names of the cases <see cref="Of(UnionDeclarationSyntax)"/> gives for the union written as
    /// <paramref name="union"/>: its type cases first, then its variants.</summary>
    public static IReadOnlyList<string> NamesOf(UnionDeclarationSyntax union) =>
        [.. union.TypeCases.Select(type => NameOf(TypeName.Of(type))), .. union.Variants.Select(variant => variant.Name ?? "")];

    private static IReadOnlyList<VariantCase> Build(UnionDeclarationSyntax union)
    {
        var typeCases = union.TypeCases;
        var variants = union.Variants;
        if (typeCases.Count == 0 && variants.Count == 0)
            return [];
        var cases = new VariantCase[typeCases.Count + variants.Count];
        for (var i = 0; i < typeCases.Count; i++)
            cases[i] = VariantCase.OfTypeCase(typeCases[i]);
        for (var i = 0; i < variants.Count; i++)
            cases[typeCases.Count + i] = VariantCase.Of(variants[i]);
        return cases;
    }

    public static string NameOf(TypeReferenceSyntax type) => NameOf(TypeName.Of(type));

    public static string NameOf(WrittenType type) => NameOf(type.Name);

    /// <summary>The name of the case a type spelled <paramref name="type"/> is: its spelling with the qualifier left
    /// off the head and off each argument.</summary>
    public static string NameOf(TypeName type)
    {
        var dot = type.Head.LastIndexOf('.');
        var name = dot >= 0 ? type.Head.Substring(dot + 1) : type.Head;
        return type.Arguments.Count == 0
            ? name
            : $"{name}<{string.Join(", ", type.Arguments.Select(NameOf))}>";
    }

    public static bool Spells(WrittenType declared, string spelled, IReadOnlyCollection<string> typeParameters) =>
        Spells(declared.Name, spelled, typeParameters);

    public static bool Spells(TypeReferenceSyntax declared, string spelled, IReadOnlyCollection<string> typeParameters) =>
        Spells(TypeName.Of(declared), spelled, typeParameters);

    public static bool Spells(TypeName declared, string spelled, IReadOnlyCollection<string> typeParameters)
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
        var name = text.Substring(start, position - start).Trim();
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
        TypeName declared, Spelling spelled, IReadOnlyCollection<string> typeParameters, Dictionary<string, string> bound)
    {
        if (declared.Arguments.Count == 0 && typeParameters.Contains(declared.Head))
        {
            var text = spelled.ToString();
            if (bound.TryGetValue(declared.Head, out var earlier))
                return string.Equals(earlier, text, StringComparison.Ordinal);
            bound[declared.Head] = text;
            return true;
        }
        var dot = declared.Head.LastIndexOf('.');
        var head = dot >= 0 ? declared.Head.Substring(dot + 1) : declared.Head;
        if (!string.Equals(head, spelled.Name, StringComparison.Ordinal)
            || declared.Arguments.Count != spelled.Arguments.Count)
            return false;
        for (var i = 0; i < declared.Arguments.Count; i++)
            if (!Fits(declared.Arguments[i], spelled.Arguments[i], typeParameters, bound))
                return false;
        return true;
    }
}
