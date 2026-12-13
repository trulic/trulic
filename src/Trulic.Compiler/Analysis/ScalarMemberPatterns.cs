using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class ScalarMemberPatterns
{
    public static IReadOnlyList<string> Scalars { get; } =
    [
        "Boolean", "Bytes", "CalendarDuration", "Date", "Decimal", "Duration", "Instant",
        "Integer", "LocalDateTime", "Rational", "String", "Time", "Uuid", "Zone",
    ];

    private static readonly HashSet<string> ScalarSet = new(Scalars, StringComparer.Ordinal);

    public static bool IsScalar(string? name) => name is not null && ScalarSet.Contains(name);

    public static IReadOnlyList<string> MembersOf(string scalar) =>
    [
        .. TemporalMembers.All
            .Where(member => member.Arity == 0 && string.Equals(member.Receiver, scalar, StringComparison.Ordinal))
            .Select(member => member.Name)
            .Concat(scalar is "String" or IntrinsicReceivers.Bytes ? ["Length"] : [])
            .Concat(IntrinsicMemberCalls.UniversalProjectionNames)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(member => member, StringComparer.Ordinal),
    ];

    public static bool Reads(string scalar, string member) =>
        MembersOf(scalar).Contains(member, StringComparer.Ordinal);

    public static bool TakesArguments(string scalar, string member) =>
        TemporalMembers.Of(scalar, member) is { Arity: > 0 }
        || IntrinsicReceivers.Carries(scalar, member)
           && TemporalMembers.Of(scalar, member) is null
           && !IntrinsicMemberCalls.ZeroArgument(member);

    internal static string? ScalarOf(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } resolved
        && analysis.DeclarationOf(resolved) is null
        && IsScalar(name)
            ? name
            : null;

    internal static BoundType? MemberTypeOf(
        BoundType scalar, string member, SourceLocation location, ModuleAnalysis analysis)
    {
        const string receiver = "__scalar";
        var access = new MemberAccessExpr(new IdentifierExpr(receiver, location), member, location);
        return HirReader.After.Read(
            access,
            new Dictionary<string, string>(StringComparer.Ordinal) { [receiver] = scalar.Name.Head },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal),
            new Dictionary<string, BoundType>(StringComparer.Ordinal) { [receiver] = scalar },
            analysis);
    }

    internal static bool MatchesEveryValue(AstNode pattern, BoundFacts typed) =>
        typed.ScalarPatternOf(pattern) is not null
        && ((ConstructExpr)pattern).Assignments.All(assignment =>
            assignment is FieldAssignment { Value: IdentifierExpr id }
            && (id.Name == "_" || HirReader.IsValueName(id.Name)));

    internal static string Refusal(string scalar, string member) =>
        TakesArguments(scalar, member)
            ? $"`{member}` on a `{scalar}` takes an argument, so a pattern cannot read it; "
              + $"read it in a guard: `_ when … => …`"
            : $"a pattern over a `{scalar}` reads no member `{member}`; it reads "
              + string.Join(", ", MembersOf(scalar).Select(name => $"`{name}`"));
}
