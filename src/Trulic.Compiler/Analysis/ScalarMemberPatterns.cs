using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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
        var resolvedBase = analysis.ResolveBaseType(scalar);
        var baseType = resolvedBase?.Base;
        if (string.Equals(member, "Length", StringComparison.Ordinal)
            && baseType is { Identity: BoundTypeIdentity.BuiltIn { Name: "String" or "Bytes" or "List" or "Map" or "Set" } })
        {
            return analysis.BuiltInType("Integer", location);
        }

        if (analysis.MemberTypeOf(scalar, member) is { } ownedField)
            return analysis.Relocate(ownedField, location);

        if (string.Equals(member, "Value", StringComparison.Ordinal)
            && resolvedBase is { AliasHops: > 0 }
            && resolvedBase.AliasPath.Count >= 2)
        {
            return analysis.Relocate(resolvedBase.AliasPath[1], location);
        }

        var signature = IntrinsicCallSignatures.Named(member)
            .FirstOrDefault(candidate => candidate.Arity == 0 && candidate.AllowsProperty);
        if (signature is not null
            && IntrinsicCallSignatures.ResultOf(
                signature,
                IntrinsicCallSignatures.ResolveReceiver(signature, scalar, analysis),
                location,
                analysis) is { } intrinsicResult)
        {
            return intrinsicResult;
        }

        if (baseType is { Identity: BoundTypeIdentity.BuiltIn { Name: var baseName } } builtIn
            && analysis.DeclarationOf(builtIn) is null)
        {
            if (TemporalMembers.Of(baseName, member) is { Arity: 0 } temporal)
                return analysis.BuiltInType(temporal.Result, location);

            if (string.Equals(baseName, IntrinsicReceivers.Bytes, StringComparison.Ordinal)
                && BytesMembers.Of(member) is { Arity: 0 }
                && BytesMembers.ResultTypeOf(member, location, analysis) is { } bytesResult)
            {
                return bytesResult;
            }
        }

        if (IntrinsicCallSignatures.CollectionOperation(member) is { AllowsProperty: true } contract
            && IntrinsicCallSignatures.Accepts(contract, 0)
            && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, scalar, analysis) is { } collection)
        {
            var collectionResult = contract.ResultKind switch
            {
                CollectionResultKind.Receiver => analysis.Relocate(collection.Base, location),
                CollectionResultKind.Walk => IntrinsicCallSignatures.WalkResult(collection, location, analysis),
                CollectionResultKind.StringList => analysis.BuiltInType("List", [analysis.BuiltInType("String", location)], location),
                CollectionResultKind.MapKeys when collection.MapKey is { } key => analysis.BuiltInType("List", [key], location),
                CollectionResultKind.MapValues when collection.MapValue is { } value => analysis.BuiltInType("List", [value], location),
                CollectionResultKind.ReduceElement when collection.Element is { } element => analysis.Relocate(element, location),
                CollectionResultKind.Boolean => analysis.BuiltInType("Boolean", location),
                CollectionResultKind.Integer => analysis.BuiltInType("Integer", location),
                CollectionResultKind.ElementOption when collection.Element is { } element => analysis.BuiltInType("Option", [element], location),
                _ => null,
            };
            if (collectionResult is not null)
                return collectionResult;
        }

        if (string.Equals(member, "Text", StringComparison.Ordinal))
            return analysis.BuiltInType("String", location);

        return null;
    }

    internal static bool MatchesEveryValue(SyntaxView pattern, BoundFacts typed)
    {
        if (typed.ScalarPatternOf(pattern) is null)
            return false;
        var fields = pattern switch
        {
            RecordPatternSyntax rec => rec.Fields,
            ConstructExpressionSyntax ctor => ctor.Assignments,
            BoundCasePatternSyntax { Fields: { } boundFields } => boundFields,
            _ => null,
        };
        return fields is not null
            && fields.All(assignment =>
                !assignment.IsMapEntry
                && (SyntaxPatternHelpers.IsWildcard(assignment.Value)
                    || SyntaxPatternHelpers.IsBinder(assignment.Value)));
    }

    internal static bool MatchesEveryValue(SyntaxNode pattern, BoundFacts typed) =>
        SyntaxView.Of(pattern) is { } view && MatchesEveryValue(view, typed);

    internal static string Refusal(string scalar, string member) =>
        TakesArguments(scalar, member)
            ? $"`{member}` on a `{scalar}` takes an argument, so a pattern cannot read it; "
              + $"read it in a guard: `_ when … => …`"
            : $"a pattern over a `{scalar}` reads no member `{member}`; it reads "
              + string.Join(", ", MembersOf(scalar).Select(name => $"`{name}`"));
}
