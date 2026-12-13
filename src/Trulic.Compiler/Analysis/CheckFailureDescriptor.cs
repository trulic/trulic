using Trulic.Compiler.Ast;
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

    public static CheckFailureDescriptor Of(
        Hir.BoundCheck check,
        string? aliasName,
        Hir.BoundTypeRef? subjectType,
        bool allowInference,
        Func<AstNode, string?>? rejectionIdentity = null) =>
        Of(check.Written, aliasName, subjectType?.Written, allowInference, rejectionIdentity);

    public static CheckFailureDescriptor Of(
        CheckClause check,
        string? aliasName,
        TypeRef? subjectType,
        bool allowInference,
        Func<AstNode, string?>? rejectionIdentity = null)
    {
        var kind = TransitionGraph.ResolveVariantName(check.RejectsExpr);
        var code = StandardCodes.Contains(kind)
            ? kind
            : aliasName is not null && string.Equals(kind, "Invalid" + aliasName, StringComparison.Ordinal)
                ? kind
                : allowInference && InferCode(check.Condition, subjectType) is { } inferred
                    ? inferred
                    : "Custom:" + kind;
        return new CheckFailureDescriptor(
            code,
            rejectionIdentity?.Invoke(check.RejectsExpr)
                ?? RejectionForms.Resolve(check.RejectsExpr)?.Spelling
                ?? kind,
            check.Because ?? FirstStringArg(check.RejectsExpr),
            check.Label);
    }

    private static string? InferCode(AstNode condition, TypeRef? subjectType)
    {
        if (IsLengthCheck(condition, out var nonEmpty))
            return nonEmpty && subjectType is { Name: "List" } ? "EmptyList" : "InvalidLength";
        return IsRangeComparison(condition) ? "OutOfRange" : null;
    }

    private static bool IsRangeComparison(AstNode node) => node switch
    {
        BinaryExpr { Operator: ">=" or "<=" or ">" or "<" } b => !ReferencesLength(b),
        BinaryExpr { Operator: "&&" } b => IsRangeComparison(b.Left) && IsRangeComparison(b.Right),
        _ => false,
    };

    private static bool IsLengthCheck(AstNode node, out bool nonEmpty)
    {
        nonEmpty = false;
        if (node is not BinaryExpr { Operator: ">=" or "<=" or ">" or "<" or "==" } b
            || b.Left is not MemberAccessExpr { MemberName: "Length" })
            return false;
        nonEmpty = (b.Operator == ">" && IsZero(b.Right)) || (b.Operator == ">=" && IsOne(b.Right));
        return true;
    }

    private static bool ReferencesLength(AstNode node) => node switch
    {
        BinaryExpr b => ReferencesLength(b.Left) || ReferencesLength(b.Right),
        MemberAccessExpr { MemberName: "Length" } => true,
        _ => false,
    };

    private static bool IsZero(AstNode node) => node is LiteralExpr { RawValue: "0" };

    private static bool IsOne(AstNode node) => node is LiteralExpr { RawValue: "1" };

    private static string? FirstStringArg(AstNode rejects) =>
        rejects is CallExpr { Arguments: { Count: > 0 } args }
            && args[0] is LiteralExpr { Kind: LiteralKind.String } literal
                ? literal.RawValue
                : null;
}
