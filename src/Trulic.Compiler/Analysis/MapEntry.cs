using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class MapEntry
{
    public const string TypeName = "Entry";

    public static IReadOnlyList<string> FieldNames { get; } = ["Key", "Value"];

    public static BoundType Of(BoundType key, BoundType value, SourceLocation location, ModuleAnalysis analysis) =>
        analysis.BuiltInType(TypeName, [key, value], location);

    public static bool Is(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: TypeName }, TypeArguments.Count: 2 };

    public static string? Describe(BoundType type, char quote = '`') =>
        Describe(type, Is, t => t.Type.Name, t => t.TypeArguments, t => t.Type.Format(), quote);

    public const string AggregateHead = "Map." + TypeName;

    public static string SpellAggregate(BoundType type)
    {
        var head = Is(type) ? AggregateHead : type.Type.Name;
        return type.TypeArguments.Count == 0
            ? head
            : $"{head}<{string.Join(", ", type.TypeArguments.Select(SpellAggregate))}>";
    }

    public static string? DescribeName(string name, char quote = '`')
    {
        if (name.IndexOf(AggregateHead + "<", StringComparison.Ordinal) < 0) return null;
        var position = 0;
        var parsed = Spelled.Read(name, ref position);
        return parsed is null || position != name.Length
            ? null
            : Describe(parsed, t => t.Name == AggregateHead && t.Arguments.Count == 2, t => t.Name,
                t => t.Arguments, t => t.Format(), quote);
    }

    private sealed record Spelled(string Name, IReadOnlyList<Spelled> Arguments)
    {
        public static Spelled? Read(string text, ref int position)
        {
            var start = position;
            while (position < text.Length && text[position] is not ('<' or '>' or ','))
                position++;
            var name = text.Substring(start, position - start).Trim();
            if (name.Length == 0) return null;
            var arguments = new List<Spelled>();
            if (position < text.Length && text[position] == '<')
            {
                do
                {
                    position++;
                    if (Read(text, ref position) is not { } argument) return null;
                    arguments.Add(argument);
                }
                while (position < text.Length && text[position] == ',');
                if (position >= text.Length || text[position] != '>') return null;
                position++;
            }
            return new Spelled(name, arguments);
        }

        public string Format()
        {
            var head = Name == AggregateHead ? TypeName : Name;
            return Arguments.Count == 0
                ? head
                : $"{head}<{string.Join(", ", Arguments.Select(argument => argument.Format()))}>";
        }
    }

    public static string Spell(BoundType type, char quote = '`') =>
        Describe(type, quote) ?? $"{quote}{type.Type.Format()}{quote}";

    public static string SpellName(string name, char quote = '`') =>
        DescribeName(name, quote) ?? $"{quote}{name}{quote}";

    public static string TypeClause(BoundType type, char quote = '`') => TypeClause(type, type.Type.Format(), quote);

    public static string TypeClause(BoundType type, string name, char quote = '`') =>
        Describe(type, quote) is { } entry ? $"is {entry}" : $"has type {quote}{name}{quote}";

    public static string SlotClause(BoundType type) => SlotClause(type, type.Type.Format());

    public static string SlotClause(BoundType type, string name) =>
        Describe(type) is { } entry ? $"that is {entry}" : $"of type `{name}`";

    private static string? Describe<T>(
        T type, Func<T, bool> isEntry, Func<T, string> name, Func<T, IReadOnlyList<T>> arguments,
        Func<T, string> format, char quote)
    {
        if (isEntry(type))
            return $"an entry of a {MapOf(type)}";
        if (!Holds(type)) return null;
        var head = name(type);
        if (head == "List" && arguments(type) is [var element] && isEntry(element))
            return $"a {quote}List{quote} of entries of a {MapOf(element)}";
        var parts = string.Join(" and ", arguments(type).Select(argument =>
            Describe(argument, isEntry, name, arguments, format, quote) ?? $"{quote}{format(argument)}{quote}"));
        return head switch
        {
            "Option" => $"an {quote}Option{quote} of {parts}",
            "List" => $"a {quote}List{quote} of {parts}",
            _ => $"a value of type {quote}{head}{quote} of {parts}",
        };

        bool Holds(T t) => isEntry(t) || arguments(t).Any(Holds);

        string MapOf(T entry) =>
            $"{quote}Map<{string.Join(", ", arguments(entry).Select(format))}>{quote}";
    }

    public static BoundType? FieldOf(BoundType type, string member) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: TypeName }, TypeArguments: [var key, var value] }
            ? member switch
            {
                "Key" => key,
                "Value" => value,
                _ => null,
            }
            : null;
}
