using System;
using System.Collections.Generic;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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

    public static CheckFailureDescriptor Of(
        Hir.BoundCheck check,
        string? aliasName,
        Hir.BoundTypeRef? subjectType,
        bool allowInference,
        Func<SyntaxNode, string?>? rejectionIdentity = null)
    {
        if (check.WrittenSyntax is { } written)
            return Of(written, aliasName, subjectType?.Head, allowInference, rejectionIdentity);

        var kind = TransitionGraph.ResolveVariantName(check.Rejects);
        var code = StandardCodes.Contains(kind)
            ? kind
            : aliasName is not null && string.Equals(kind, "Invalid" + aliasName, StringComparison.Ordinal)
                ? kind
                : "Custom:" + kind;
        return new CheckFailureDescriptor(
            code,
            rejectionIdentity?.Invoke(check.Rejects.Syntax)
                ?? RejectionForms.Resolve(check.Rejects)?.Spelling
                ?? kind,
            check.Because ?? check.Message,
            check.Label);
    }

    public static CheckFailureDescriptor Of(
        CheckClauseSyntax check,
        string? aliasName,
        TypeReferenceSyntax? subjectType,
        bool allowInference,
        Func<SyntaxNode, string?>? rejectionIdentity = null) =>
        Of(check, aliasName, subjectType?.Name, allowInference, rejectionIdentity);

    public static CheckFailureDescriptor Of(
        CheckClauseSyntax check,
        string? aliasName,
        string? subjectTypeName,
        bool allowInference,
        Func<SyntaxNode, string?>? rejectionIdentity = null)
    {
        var rejects = check.RejectsExpr;
        var kind = TransitionGraph.ResolveVariantName(rejects);
        var code = StandardCodes.Contains(kind)
            ? kind
            : aliasName is not null && string.Equals(kind, "Invalid" + aliasName, StringComparison.Ordinal)
                ? kind
                : allowInference && check.Condition is { } condition && InferCode(condition, subjectTypeName) is { } inferred
                    ? inferred
                    : "Custom:" + kind;
        return new CheckFailureDescriptor(
            code,
            (rejects is not null ? rejectionIdentity?.Invoke(rejects.Node) : null)
                ?? RejectionForms.Resolve(rejects)?.Spelling
                ?? kind,
            check.Because ?? FirstStringArg(rejects),
            check.Label);
    }

    private static string? InferCode(SyntaxView condition, string? subjectTypeName)
    {
        if (IsLengthCheck(condition, out var nonEmpty))
            return nonEmpty && string.Equals(subjectTypeName, "List", StringComparison.Ordinal) ? "EmptyList" : "InvalidLength";
        return IsRangeComparison(condition) ? "OutOfRange" : null;
    }

    private static bool IsRangeComparison(SyntaxView? node) => node switch
    {
        ParenthesizedExpressionSyntax paren => IsRangeComparison(paren.Expression),
        BinaryExpressionSyntax { Operator: ">=" or "<=" or ">" or "<" } b => !ReferencesLength(b),
        BinaryExpressionSyntax { Operator: "&&" } b => IsRangeComparison(b.Left) && IsRangeComparison(b.Right),
        _ => false,
    };

    private static bool IsLengthCheck(SyntaxView? node, out bool nonEmpty)
    {
        nonEmpty = false;
        while (node is ParenthesizedExpressionSyntax paren)
            node = paren.Expression;
        if (node is not BinaryExpressionSyntax { Operator: ">=" or "<=" or ">" or "<" or "==" } b
            || b.Left is not MemberAccessExpressionSyntax { MemberName: "Length" })
            return false;
        nonEmpty = (b.Operator == ">" && IsZero(b.Right)) || (b.Operator == ">=" && IsOne(b.Right));
        return true;
    }

    private static bool ReferencesLength(SyntaxView? node) => node switch
    {
        ParenthesizedExpressionSyntax paren => ReferencesLength(paren.Expression),
        BinaryExpressionSyntax b => ReferencesLength(b.Left) || ReferencesLength(b.Right),
        MemberAccessExpressionSyntax { MemberName: "Length" } => true,
        _ => false,
    };

    private static bool IsZero(SyntaxView? node) => node is LiteralExpressionSyntax { RawValue: "0" };

    private static bool IsOne(SyntaxView? node) => node is LiteralExpressionSyntax { RawValue: "1" };

    private static string? FirstStringArg(SyntaxView? rejects) =>
        rejects is CallExpressionSyntax { Arguments: { Count: > 0 } args }
            && args[0] is LiteralExpressionSyntax { LiteralKind: LiteralKind.String } literal
                ? literal.RawValue
                : null;
}
