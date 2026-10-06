using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>The comparison a verify-shaped row states, and the scope in which
/// its claim tier reads that comparison. The subject takes the declaration's
/// success type. <see cref="ExpressionRootEnumerator.ClaimScope"/> supplies
/// the proof or conjecture bindings.</summary>
internal static class ClaimRowComparison
{
    private const string SubjectBinding = "it!";

    public static BinaryExpr Lower(VerifyAssertion assertion) =>
        new(
            new IdentifierExpr(SubjectBinding, assertion.Location),
            assertion.Expected.ComparisonOp,
            assertion.Expected.EqualityValue!,
            assertion.Location);

    public static bool HasTargetTypedLiteralComparand(
        VerifyAssertion assertion, ModuleAnalysis analysis) =>
        assertion.Expected.EqualityValue is LiteralExpr
        or UnaryExpr
        {
            Operator: "-",
            Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal },
        }
        || assertion.Expected.EqualityValue is CallExpr call
        && ScalarLiteralConstructors.Classify(call, analysis) is not null;

    public static bool DispatchesAliasOwner(
        VerifyAssertion assertion,
        ClaimKind? kind,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (HasTargetTypedLiteralComparand(assertion, analysis)) return false;
        if (kind is not null) return true;
        var comparison = Lower(assertion);
        var left = ExpressionTypes.TypeNameOf(comparison.Left, scope, analysis);
        var right = ExpressionTypes.TypeNameOf(comparison.Right, scope, analysis);
        return AliasMixingAnalyzer.OwnsDistinctAliasComparison(left, right, analysis);
    }

    /// <summary>
    /// The declared types of the names <see cref="Scope"/> binds, the row
    /// subject's whole success type included, so a rule that needs a type's
    /// arguments (an <c>Option</c> payload) reads them.
    /// </summary>
    public static Dictionary<string, TypeRef> Types(
        TypeRef success,
        IReadOnlyList<ForallBinding> bindings,
        FunctionDecl owner,
        ClaimKind? kind)
    {
        var types = kind is { } claim
            ? ExpressionRootEnumerator.ClaimScope(bindings, owner, claim).Types
            : new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        types[SubjectBinding] = success;
        return types;
    }

    public static Dictionary<string, string> Scope(
        string success,
        IReadOnlyList<ForallBinding> bindings,
        FunctionDecl owner,
        ClaimKind? kind)
    {
        var scope = kind is { } claim
            ? ExpressionRootEnumerator.ClaimScope(bindings, owner, claim).Scope
            : new Dictionary<string, string>(System.StringComparer.Ordinal);
        scope[SubjectBinding] = success;
        return scope;
    }
}
