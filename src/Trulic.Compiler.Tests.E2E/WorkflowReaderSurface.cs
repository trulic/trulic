using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Finds every member of the workflow reader that matches text or reads a node.
/// The set comes from the source, so the enumeration cannot omit a member.
/// </summary>
/// <remarks>
/// The reader is parsed, not searched. A gate whose lesson is that text
/// matching loses to structure must not read its own source as text.
/// </remarks>
internal static class WorkflowReaderSurface
{
    /// <summary>
    /// A call by one of these names matches text, or reads a value out of a
    /// node. Either way its member decides what the gate understands.
    /// </summary>
    private static readonly HashSet<string> MatcherCalls = new(StringComparer.Ordinal)
    {
        "IsMatch", "Match", "Matches", "Replace", "Split",
        "Contains", "StartsWith", "EndsWith", "IndexOf",
        "Scalar", "Map", "Entries", "TryGetValue",
    };

    /// <summary>
    /// Names each member whose body carries at least one such call.
    /// </summary>
    public static IReadOnlyList<string> MatchingMembers(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var members = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            var name = NameOf(member);
            if (name is not null && CarriesAMatcher(member))
            {
                members.Add(name);
            }
        }

        return members.ToList();
    }

    /// <summary>
    /// A call inside a nested member belongs to that member. A containing type
    /// therefore never absorbs the calls of the members it holds.
    /// </summary>
    private static bool CarriesAMatcher(MemberDeclarationSyntax member) =>
        member.DescendantNodes(node => node == member || node is not MemberDeclarationSyntax)
            .OfType<InvocationExpressionSyntax>()
            .Select(CalledName)
            .Any(MatcherCalls.Contains);

    private static string CalledName(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => "",
        };

    private static string? NameOf(MemberDeclarationSyntax member) =>
        member switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            _ => null,
        };
}
