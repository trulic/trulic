using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The element a <c>Map</c> walks as (#1103): <c>Entry&lt;K, V&gt;</c>, with
/// the field <c>Key</c> of type <c>K</c> and the field <c>Value</c> of type
/// <c>V</c>. A callback over a map receives one, and a walk that gives
/// elements back gives entries. It lowers to the host's
/// <c>KeyValuePair&lt;K, V&gt;</c>, whose members have the same two names.
/// <para>
/// The binder gives the type, and no declaration can write it: the name is not
/// in <see cref="SymbolTable"/>. A module that declares or imports its own
/// <c>Entry</c> keeps that declaration, and its walks keep this type, because
/// a name-keyed scope records no name for an entry
/// (<see cref="Binding.ExpressionTypes.ScopeName(BoundType)"/>). §3.12 states
/// the surface.
/// </para>
/// </summary>
internal static class MapEntry
{
    /// <summary>The name the type has in a diagnostic.</summary>
    public const string TypeName = "Entry";

    /// <summary>The fields of an entry, in order: the member metadata the
    /// binder and the language server both read.</summary>
    public static IReadOnlyList<string> FieldNames { get; } = ["Key", "Value"];

    /// <summary>The entry of a map with these key and value types.</summary>
    public static BoundType Of(BoundType key, BoundType value, SourceLocation location, ModuleAnalysis analysis) =>
        analysis.BuiltInType(TypeName, [key, value], location);

    /// <summary>Whether <paramref name="type"/> is the built-in entry.</summary>
    public static bool Is(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: TypeName }, TypeArguments.Count: 2 };

    /// <summary>
    /// How a diagnostic names <paramref name="type"/> when it is or holds an
    /// entry. No declaration can write the type (§3.12), so a diagnostic
    /// describes it in words: "an entry of a `Map&lt;String, Integer&gt;`",
    /// "an `Option` of an entry of a `Map&lt;String, Integer&gt;`" and
    /// "a `List` of entries of a `Map&lt;String, Integer&gt;`". Null for a
    /// type that holds no entry, which a diagnostic writes as it is spelled.
    /// <paramref name="quote"/> is the mark the message puts round a type.
    /// </summary>
    public static string? Describe(BoundType type, char quote = '`') =>
        Describe(type, Is, t => t.Type.Name, t => t.TypeArguments, t => t.Type.Format(), quote);

    /// <summary>
    /// The head of the built-in entry in a type an arithmetic rule names by
    /// text (<see cref="SpellAggregate"/>). <c>Map</c> is a keyword, so no
    /// declaration, module or import can write this head, and a module's own
    /// <c>Entry</c> is never read as the built-in entry (#1143).
    /// </summary>
    public const string AggregateHead = "Map." + TypeName;

    /// <summary>
    /// The text an arithmetic rule names <paramref name="type"/> by
    /// (<see cref="Binding.ExpressionTypes.AggregateName"/>): the type as it is
    /// written, with the built-in entry headed <see cref="AggregateHead"/>.
    /// </summary>
    public static string SpellAggregate(BoundType type)
    {
        var head = Is(type) ? AggregateHead : type.Type.Name;
        return type.TypeArguments.Count == 0
            ? head
            : $"{head}<{string.Join(", ", type.TypeArguments.Select(SpellAggregate))}>";
    }

    /// <summary>
    /// <see cref="Describe(BoundType, char)"/> for a type an arithmetic rule
    /// names by text (<see cref="SpellAggregate"/>). Null for a name that
    /// holds no entry.
    /// </summary>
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

    /// <summary>A type as <see cref="SpellAggregate"/> writes it.</summary>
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

        /// <summary>The type as a program writes it: the built-in entry is
        /// <c>Entry&lt;K, V&gt;</c> here, as in a bound type's own text.</summary>
        public string Format()
        {
            var head = Name == AggregateHead ? TypeName : Name;
            return Arguments.Count == 0
                ? head
                : $"{head}<{string.Join(", ", Arguments.Select(argument => argument.Format()))}>";
        }
    }

    /// <summary>The words for <paramref name="type"/>, or the type in
    /// quotes when it holds no entry.</summary>
    public static string Spell(BoundType type, char quote = '`') =>
        Describe(type, quote) ?? $"{quote}{type.Type.Format()}{quote}";

    /// <summary>The words for a type named by text, or the name in quotes
    /// when it holds no entry.</summary>
    public static string SpellName(string name, char quote = '`') =>
        DescribeName(name, quote) ?? $"{quote}{name}{quote}";

    /// <summary>What a diagnostic says a value of <paramref name="type"/>
    /// is: "has type `T`", or "is an entry of a `Map&lt;K, V&gt;`" for a type
    /// that holds an entry.</summary>
    public static string TypeClause(BoundType type, char quote = '`') => TypeClause(type, type.Type.Format(), quote);

    /// <summary><see cref="TypeClause(BoundType, char)"/> with the type
    /// named as <paramref name="name"/> (<see cref="TypeProse.Spellings"/>).</summary>
    public static string TypeClause(BoundType type, string name, char quote = '`') =>
        Describe(type, quote) is { } entry ? $"is {entry}" : $"has type {quote}{name}{quote}";

    /// <summary>The type a slot takes: "of type `T`", or "that is an entry
    /// of a `Map&lt;K, V&gt;`".</summary>
    public static string SlotClause(BoundType type) => SlotClause(type, type.Type.Format());

    /// <summary><see cref="SlotClause(BoundType)"/> with the type named as
    /// <paramref name="name"/>.</summary>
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
        // An `Option` and a `List` are what a walk over a map gives back; any
        // other container takes the article-free form.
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

    /// <summary>The type of the field <paramref name="member"/> on an entry,
    /// or null when <paramref name="type"/> is no entry or has no such
    /// field.</summary>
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
