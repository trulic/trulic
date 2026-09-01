using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses <c>==</c> / <c>!=</c> over two DIFFERENT governed scalars (#789).
///
/// <para>The emitter lowers every equality through
/// <c>TrulicEquality.AreEqual&lt;T&gt;</c>. Mismatched operand types leave
/// <c>T</c> with no inference, so the author reads CS0411 naming a C# helper
/// nothing in the source spells. One refusal at the equality site closes every
/// pair; the legal-pair table is <see cref="ScalarSlotFit.EqualityAccepts"/> —
/// identical declared bases only (after alias chains). Slot widenings do not
/// apply here.</para>
///
/// <para>Sites: expression <see cref="BinaryExpr"/> comparisons, and verify /
/// conjecture / proof row equality expectations
/// (<see cref="VerifyExpectation.EqualityValue"/> against the subject's success
/// type). A row's <c>==</c> is never a <see cref="BinaryExpr"/>, so the walk
/// over expression roots alone would miss it.</para>
///
/// <para>Positive determination on BOTH operands. An untyped or non-governed
/// side declines, because over-fire is the expensive failure for a
/// non-overridable error. Sibling-alias pairs
/// (<see cref="DiagnosticCodes.DistinctAliasMixing"/>) keep that cause alone —
/// this pass declines where alias mixing already owns the site.</para>
/// </summary>
public static class ScalarEqualityAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=" };

    private static readonly IReadOnlyDictionary<string, string> EmptyScope =
        new Dictionary<string, string>();

    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates,
    /// plus each verify-shaped row's own equality expectation against the
    /// subject's success type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var analysis = ModuleAnalysis.Build(module, allModules);

        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(
                root.Node, root.Scope, analysis, [], IsCandidate))
            {
                if (site.Node is BinaryExpr binary)
                    CheckBinary(binary, site.Scope, analysis, diagnostics);
            }
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successBase = analysis.ResolveBaseTypeName(
                ExternContracts.GetSuccessType(fn).Name);
            foreach (var block in fn.VerifyBlocks)
                CheckAssertions(block.Assertions, successBase, analysis, diagnostics);
            foreach (var block in fn.ConjectureBlocks)
                CheckAssertions(block.Assertions, successBase, analysis, diagnostics);
            foreach (var block in fn.ProofBlocks)
                CheckAssertions(block.Assertions, successBase, analysis, diagnostics);
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator);

    private static void CheckAssertions(
        IReadOnlyList<VerifyAssertion> assertions,
        string? successBase,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            var expected = assertion.Expected;
            if (!Operators.Contains(expected.ComparisonOp))
                continue;
            if (expected.EqualityValue is null)
                continue;
            CheckPair(
                successBase,
                ExpectedBase(expected.EqualityValue, successBase, analysis),
                expected.ComparisonOp,
                assertion.Location,
                leftDeclared: null,
                rightDeclared: null,
                analysis,
                diagnostics);
        }
    }

    private static string? ExpectedBase(
        AstNode expected, string? successBase, ModuleAnalysis analysis)
    {
        if (successBase is not null
            && ExpressionTypes.NumericLiteralSpellsBase(expected, successBase))
        {
            return successBase;
        }
        if (expected is LiteralExpr lit
            && successBase is not null
            && ExpressionTypes.LiteralSpellsBase(lit, successBase))
        {
            return successBase;
        }
        return ExpressionTypes.BaseTypeOf(expected, EmptyScope, analysis);
    }

    private static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var (left, right) = ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        var leftDeclared = ExpressionTypes.ResolveDeclaredType(node.Left, scope, analysis);
        var rightDeclared = ExpressionTypes.ResolveDeclaredType(node.Right, scope, analysis);
        CheckPair(
            left, right, node.Operator, node.Location,
            leftDeclared, rightDeclared, analysis, diagnostics);
    }

    private static void CheckPair(
        string? left,
        string? right,
        string op,
        SourceLocation location,
        string? leftDeclared,
        string? rightDeclared,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        if (SiblingAliasesOwnTheSite(leftDeclared, rightDeclared, analysis))
            return;
        if (!ScalarSlotFit.Governs(left, right))
            return;
        if (ScalarSlotFit.EqualityAccepts(left!, right!))
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"`{left} {op} {right}` is not an equality this language defines. "
            + ScalarSlotFit.Capitalised(ScalarSlotFit.EqualityRemedy(left!, right!)) + ".",
            DiagnosticSeverity.Error,
            location));
    }

    /// <summary>
    /// Two DISTINCT constrained aliases that are not chain-related —
    /// <see cref="DiagnosticCodes.DistinctAliasMixing"/> owns that site, so
    /// this rule declines rather than stacking a second cause.
    /// </summary>
    private static bool SiblingAliasesOwnTheSite(
        string? leftDeclared, string? rightDeclared, ModuleAnalysis analysis)
    {
        if (leftDeclared is null || rightDeclared is null) return false;
        if (string.Equals(leftDeclared, rightDeclared, System.StringComparison.Ordinal))
            return false;
        if (!analysis.IsAliasName(leftDeclared) || !analysis.IsAliasName(rightDeclared))
            return false;
        return !analysis.AliasChainContains(leftDeclared, rightDeclared)
            && !analysis.AliasChainContains(rightDeclared, leftDeclared);
    }
}
