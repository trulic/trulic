using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal sealed record CheckFailureDescriptor(
    string Code,
    string RejectionKind,
    string? Message,
    string? Label)
{
    private static readonly HashSet<string> StandardCodes = new(StringComparer.Ordinal)
    {
        "MissingRequired", "InvalidFormat", "OutOfRange", "InvalidLength",
        "EmptyList", "UnknownUnionTag", "UnknownEnumValue", "MissingTimeZone",
    };

    /// <summary>How a boundary reports that <paramref name="check"/> failed. A kind without a standard name takes the code
    /// that <paramref name="inferFrom"/>, the lowered condition, gives; null infers no code.</summary>
    public static CheckFailureDescriptor Of(BoundCheck check, string? aliasName, CoreExpr? inferFrom, string? rejectionIdentity)
    {
        var kind = TransitionGraph.ResolveVariantName(check.Rejects);
        var isNamed = StandardCodes.Contains(kind)
            || aliasName is not null && string.Equals(kind, "Invalid" + aliasName, StringComparison.Ordinal);
        return new CheckFailureDescriptor(
            isNamed ? kind : inferFrom is null ? "Custom:" + kind : InferCode(inferFrom) ?? "Custom:" + kind,
            rejectionIdentity ?? RejectionForms.Resolve(check.Rejects)?.Spelling ?? kind,
            check.Message,
            check.Label);
    }

    private static string? InferCode(CoreExpr condition) => condition switch
    {
        CoreBinary { Left: var length, Right: var limit } bound when ReadsInput(length) && LengthOwner(length) is { } owner =>
            LengthCode(owner, bound.Operator, limit),
        CoreBinary { Left: var limit, Right: var length } bound
            when ReadsInput(length) && !ReadsInput(limit) && LengthOwner(length) is { } owner =>
            LengthCode(owner, Mirrored(bound.Operator), limit),
        _ => IsRange(condition) ? "OutOfRange" : null,
    };

    private static string? LengthCode(BoundType owner, CoreBinaryOperator op, CoreExpr limit) => (op, limit) switch
    {
        (CoreBinaryOperator.Greater, CoreLiteral { Value: "0" }) or (CoreBinaryOperator.GreaterOrEqual, CoreLiteral { Value: "1" })
            when owner.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } => "EmptyList",
        (CoreBinaryOperator.Greater or CoreBinaryOperator.GreaterOrEqual or CoreBinaryOperator.Less
            or CoreBinaryOperator.LessOrEqual or CoreBinaryOperator.Equal, _) => "InvalidLength",
        _ => null,
    };

    private static CoreBinaryOperator Mirrored(CoreBinaryOperator op) => op switch
    {
        CoreBinaryOperator.Greater => CoreBinaryOperator.Less,
        CoreBinaryOperator.GreaterOrEqual => CoreBinaryOperator.LessOrEqual,
        CoreBinaryOperator.Less => CoreBinaryOperator.Greater,
        CoreBinaryOperator.LessOrEqual => CoreBinaryOperator.GreaterOrEqual,
        _ => op,
    };

    private static bool IsRange(CoreExpr condition) => condition switch
    {
        CoreBinary { Operator: CoreBinaryOperator.And } both => IsRange(both.Left) && IsRange(both.Right),
        CoreBinary { Operator: CoreBinaryOperator.Greater or CoreBinaryOperator.GreaterOrEqual
            or CoreBinaryOperator.Less or CoreBinaryOperator.LessOrEqual } => !ReadsLength(condition),
        _ => false,
    };

    // The length of a constant is a limit, not the value that the check judges.
    private static bool ReadsInput(CoreExpr expr) =>
        CoreWalk.DescendantsAndSelf(expr).Any(node => node is CoreSelf or CoreIt or CoreLocalRef);

    private static bool ReadsLength(CoreExpr expr) =>
        LengthOwner(expr) is not null || expr is CoreBinary binary && (ReadsLength(binary.Left) || ReadsLength(binary.Right));

    /// <summary>The built-in type whose <c>Length</c> <paramref name="expr"/> reads, past any alias; null for any other
    /// expression, such as a field named <c>Length</c>.</summary>
    private static BoundType? LengthOwner(CoreExpr expr) => expr is CoreIntrinsicCall { Name: "Length", Owner: { } owner } ? owner : null;
}
