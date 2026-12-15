using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The row kinds a function can carry, DERIVED from
/// <see cref="FunctionDeclarationSyntax"/> rather than listed: every member holding a list
/// of blocks whose <c>Assertions</c> are <see cref="VerifyRowSyntax"/>es.
/// <para>
/// A hand-written list passes on the day a fourth kind is added and gates
/// nothing, so every consumer that must span the axis reads it from here.
/// <c>TypeChecker.RowsOf</c> is the same rule on the production side.
/// </para>
/// </summary>
internal static class RowBearingBlocks
{
    /// <summary>The source keyword each row-bearing block kind is spelled with.</summary>
    internal static IReadOnlyList<string> Keywords { get; } = Derive();

    /// <summary>
    /// <see cref="Keywords"/> as lexer token kinds, for a consumer reading a
    /// token stream rather than an AST.
    /// </summary>
    internal static IReadOnlySet<TokenKind> TokenKinds { get; } =
        Keywords.Select(k => Token.Keywords[k]).ToHashSet();

    /// <summary>
    /// The keyword that OPENS a block of the kind <paramref name="keyword"/>
    /// names. A <c>forall</c> block is a <c>verify</c> block with <c>forall</c>
    /// after its label (#922); every other kind opens with its own keyword.
    /// </summary>
    internal static string Opening(string keyword) => keyword == "forall" ? "verify" : keyword;

    private static string[] Derive()
    {
        var fn = typeof(FunctionDeclarationSyntax);
        var members = fn.GetProperties()
            .Select(p => p.PropertyType)
            .Concat(fn.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType));

        return members
            .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            .Select(t => t.GetGenericArguments()[0])
            .Where(HoldsAssertions)
            .Select(t => t.Name.EndsWith("BlockSyntax", StringComparison.Ordinal)
                ? t.Name.Substring(0, t.Name.Length - "BlockSyntax".Length).ToLowerInvariant()
                : t.Name.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool HoldsAssertions(Type blockType) =>
        blockType.GetProperties().Any(p =>
            p.Name == "Assertions"
            && p.PropertyType.IsGenericType
            && p.PropertyType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
            && p.PropertyType.GetGenericArguments()[0] == typeof(VerifyRowSyntax));
}
