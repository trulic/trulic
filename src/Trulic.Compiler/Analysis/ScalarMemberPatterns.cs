using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The members a field pattern reads off a built-in scalar (#1249):
/// <c>String { Length: 0 }</c>, <c>Date { DayOfWeek: Saturday }</c>. A field
/// is a value member the receiver tables give the scalar, and it reads what
/// the same member access reads, so <c>s.Length</c> and
/// <c>String { Length: n }</c> cannot answer differently.
/// </summary>
public static class ScalarMemberPatterns
{
    /// <summary>The built-in scalars a field pattern may destructure. A
    /// built-in union (<c>DayOfWeek</c>, <c>Locale</c>) is matched by its
    /// cases instead, and a generic or an error name is no scalar.</summary>
    public static IReadOnlyList<string> Scalars { get; } =
    [
        "Boolean", "Bytes", "CalendarDuration", "Date", "Decimal", "Duration", "Instant",
        "Integer", "LocalDateTime", "Rational", "String", "Time", "Uuid", "Zone",
    ];

    private static readonly HashSet<string> ScalarSet = new(Scalars, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="name"/> is a scalar a field pattern
    /// destructures.</summary>
    public static bool IsScalar(string? name) => name is not null && ScalarSet.Contains(name);

    /// <summary>The members a field pattern over <paramref name="scalar"/>
    /// reads, in name order: the zero-argument members §3.1 gives it, which
    /// are its time components and calendar members (<see cref="TemporalMembers"/>),
    /// <c>Length</c> of a <c>String</c> or a <c>Bytes</c>, and the projections
    /// every value carries. <c>Reverse</c> gives the scalar back, so a pattern
    /// has nothing to read through it.</summary>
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

    /// <summary>Whether a field pattern over <paramref name="scalar"/> reads
    /// <paramref name="member"/>.</summary>
    public static bool Reads(string scalar, string member) =>
        MembersOf(scalar).Contains(member, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="scalar"/> carries
    /// <paramref name="member"/> as a member that takes an argument, which no
    /// pattern can pass.</summary>
    public static bool TakesArguments(string scalar, string member) =>
        TemporalMembers.Of(scalar, member) is { Arity: > 0 }
        || IntrinsicReceivers.Carries(scalar, member)
           && TemporalMembers.Of(scalar, member) is null
           && !IntrinsicMemberCalls.ZeroArgument(member);

    /// <summary>The built-in scalar <paramref name="type"/> is, through its
    /// aliases, or null for any other type.</summary>
    internal static string? ScalarOf(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } resolved
        && analysis.DeclarationOf(resolved) is null
        && IsScalar(name)
            ? name
            : null;

    /// <summary>The type <paramref name="member"/> gives on a value of
    /// <paramref name="scalar"/>: the type the binder gives the member access
    /// <c>value.member</c>.</summary>
    internal static BoundType? MemberTypeOf(
        BoundType scalar, string member, SourceLocation location, ModuleAnalysis analysis)
    {
        const string receiver = "__scalar";
        var access = new MemberAccessExpr(new IdentifierExpr(receiver, location), member, location);
        return Binding.ExpressionTypes.Read(
            access,
            new Dictionary<string, string>(StringComparer.Ordinal) { [receiver] = scalar.Type.Name },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal),
            new Dictionary<string, BoundType>(StringComparer.Ordinal) { [receiver] = scalar },
            analysis);
    }

    /// <summary>Whether a pattern is a field pattern over a built-in scalar:
    /// its head names one. A module declares no type of a built-in name
    /// (<c>TRULIC2003</c>), and the binder refuses a head that is not the
    /// subject's type, so the head alone answers.</summary>
    public static bool IsScalarPattern(AstNode pattern) =>
        pattern is ConstructExpr { Type: { TypeArgs.Count: 0 } head } && IsScalar(head.Name);

    /// <summary>Whether a field pattern over a scalar matches every value of
    /// it: each field binds a name or is <c>_</c>.</summary>
    public static bool MatchesEveryValue(AstNode pattern) =>
        IsScalarPattern(pattern)
        && ((ConstructExpr)pattern).Assignments.All(assignment =>
            assignment is FieldAssignment { Value: IdentifierExpr id }
            && (id.Name == "_" || Binding.ExpressionTypes.IsValueName(id.Name)));

    /// <summary>Whether a field pattern over a scalar reads no member: each
    /// field is <c>_</c>. Its emitted arm tests nothing in a <c>when</c>, so
    /// the host switch reads it as total.</summary>
    public static bool ReadsNoMember(AstNode pattern) =>
        IsScalarPattern(pattern)
        && ((ConstructExpr)pattern).Assignments.All(assignment => Binding.ExpressionTypes.IsWildcard(assignment.Value));

    /// <summary>The refusal of a field name the scalar does not let a
    /// pattern read, with the members it does.</summary>
    internal static string Refusal(string scalar, string member) =>
        TakesArguments(scalar, member)
            ? $"`{member}` on a `{scalar}` takes an argument, so a pattern cannot read it; "
              + $"read it in a guard: `_ when … => …`"
            : $"a pattern over a `{scalar}` reads no member `{member}`; it reads "
              + string.Join(", ", MembersOf(scalar).Select(name => $"`{name}`"));
}
