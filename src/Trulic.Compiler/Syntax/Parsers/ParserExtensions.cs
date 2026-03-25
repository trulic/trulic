using Superpower;
using Superpower.Model;

namespace Trulic.Compiler.Syntax.Parsers;

/// <summary>
/// Unit type replacing Pidgin.Unit for parsers that discard their result.
/// </summary>
public readonly struct Unit
{
#pragma warning disable CA1805
    public static readonly Unit Value = default;
#pragma warning restore CA1805
}

/// <summary>
/// Optional result type replacing Pidgin.Maybe&lt;T&gt; for parsers using .Optional().
/// </summary>
internal readonly struct Maybe<T>
{
    public bool HasValue { get; }
    public T Value { get; }

    private Maybe(T value)
    {
        HasValue = true;
        Value = value;
    }

    public static Maybe<T> Just(T value) => new(value);
#pragma warning disable CA1805
    public static readonly Maybe<T> Nothing = default;
#pragma warning restore CA1805
}

/// <summary>
/// Extension methods providing Pidgin-equivalent combinators missing from Superpower.
/// </summary>
internal static class ParserExtensions
{
    /// <summary>
    /// Parses first, then second, returning only first's result.
    /// Equivalent to Pidgin's .Before().
    /// </summary>
    public static TokenListParser<TokenKind, T> Before<T, U>(
        this TokenListParser<TokenKind, T> first,
        TokenListParser<TokenKind, U> second)
    {
        return from a in first
               from _ in second
               select a;
    }

    /// <summary>
    /// Parses zero or more occurrences, discarding results.
    /// Equivalent to Pidgin's .SkipMany().
    /// </summary>
    public static TokenListParser<TokenKind, Unit> IgnoreMany<T>(
        this TokenListParser<TokenKind, T> parser)
    {
        return parser.Many().Value(Unit.Value);
    }

    /// <summary>
    /// Parses one or more occurrences, discarding results.
    /// Equivalent to Pidgin's .SkipAtLeastOnce().
    /// </summary>
    public static TokenListParser<TokenKind, Unit> IgnoreAtLeastOnce<T>(
        this TokenListParser<TokenKind, T> parser)
    {
        return parser.AtLeastOnce().Value(Unit.Value);
    }

    /// <summary>
    /// Parses items separated by a delimiter, with an optional trailing delimiter.
    /// Returns zero or more items.
    /// Equivalent to Pidgin's .SeparatedAndOptionallyTerminated().
    /// </summary>
    public static TokenListParser<TokenKind, T[]> SeparatedAndOptionallyTerminated<T, U>(
        this TokenListParser<TokenKind, T> parser,
        TokenListParser<TokenKind, U> separator)
    {
        var atLeastOne =
            from first in parser
            from rest in separator.IgnoreThen(parser).Try().Many()
            from _trailing in separator.Try().Optional()
            select Prepend(first, rest);

        return atLeastOne.Or(Parse.Return<TokenKind, T[]>(Array.Empty<T>()));
    }

    /// <summary>
    /// Optional parser returning Maybe&lt;T&gt; with .HasValue/.Value pattern.
    /// Equivalent to Pidgin's .Optional().
    /// </summary>
    public static TokenListParser<TokenKind, Maybe<T>> Optional<T>(
        this TokenListParser<TokenKind, T> parser)
    {
        return parser.Select(Maybe<T>.Just)
            .Or(Parse.Return<TokenKind, Maybe<T>>(Maybe<T>.Nothing));
    }

    private static T[] Prepend<T>(T first, T[] rest)
    {
        var result = new T[rest.Length + 1];
        result[0] = first;
        Array.Copy(rest, 0, result, 1, rest.Length);
        return result;
    }
}
