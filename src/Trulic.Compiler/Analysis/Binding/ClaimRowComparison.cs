using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>The comparison a verify-shaped row states, and the scope in which
/// its claim tier reads that comparison. The subject takes the declaration's
/// success type. <see cref="ExpressionRootEnumerator.ClaimScope"/> supplies
/// the <c>forall</c> bindings.</summary>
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
        // A `Some(<literal>)` expectation is the same literal one envelope in
        // (#970): the slot target-types the payload exactly as it does the
        // bare literal.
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
        bool forall,
        IReadOnlyDictionary<string, string> scope,
        ExpressionTypes.SiteTypes site,
        ModuleAnalysis analysis)
    {
        if (HasTargetTypedLiteralComparand(assertion, analysis)) return false;
        if (forall) return true;
        var comparison = Lower(assertion);
        var left = ExpressionTypes.Read(comparison.Left, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        var right = ExpressionTypes.Read(comparison.Right, scope, site.Types, site.BoundTypes, analysis, site.Binders);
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
