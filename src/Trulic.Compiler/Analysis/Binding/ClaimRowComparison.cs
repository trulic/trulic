using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Binding;

internal static class ClaimRowComparison
{
    internal const string SubjectBinding = "it!";

    public static BinaryExpr Lower(VerifyAssertion assertion) =>
        new(
            new IdentifierExpr(SubjectBinding, assertion.Location),
            assertion.Expected.ComparisonOp,
            assertion.Expected.EqualityValue!,
            assertion.Location);

    public static bool HasTargetTypedLiteralComparand(
        VerifyAssertion assertion, ModuleAnalysis analysis) =>
        IsTargetTypedLiteral(assertion.Expected.EqualityValue)
        || assertion.Expected.EqualityValue is SomeExpr some && IsTargetTypedLiteral(some.Value)
        || assertion.Expected.EqualityValue is CallExpr call
        && ScalarLiteralConstructors.Classify(call, analysis) is not null;

    private static bool IsTargetTypedLiteral(AstNode? value) =>
        value is LiteralExpr
        or UnaryExpr
        {
            Operator: "-",
            Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal },
        };

    public static bool DispatchesAliasOwner(
        VerifyAssertion assertion,
        ModuleAnalysis analysis)
    {
        if (HasTargetTypedLiteralComparand(assertion, analysis)) return false;
        return true;
    }

    public static Dictionary<string, TypeRef> Types(
        TypeRef success,
        IReadOnlyList<ForallBinding> bindings,
        FunctionDecl owner,
        bool forall)
    {
        var types = forall
            ? ExpressionRootEnumerator.ClaimScope(bindings, owner).Types
            : new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        types[SubjectBinding] = success;
        return types;
    }

    public static Dictionary<string, string> Scope(
        string success,
        IReadOnlyList<ForallBinding> bindings,
        FunctionDecl owner,
        bool forall)
    {
        var scope = forall
            ? ExpressionRootEnumerator.ClaimScope(bindings, owner).Scope
            : new Dictionary<string, string>(System.StringComparer.Ordinal);
        scope[SubjectBinding] = success;
        return scope;
    }
}
