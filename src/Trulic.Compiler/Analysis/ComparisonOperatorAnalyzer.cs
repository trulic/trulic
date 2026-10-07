using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Answers an ordering operator (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>,
/// <c>&gt;=</c>) written as a <c>verify</c> / <c>proof</c> / <c>conjecture</c>
/// ROW, by lowering the row to the comparison it states and handing that to the
/// rules that own the question (#404, #908).
///
/// <para>A row states a comparison without writing one: its operator lives in
/// <see cref="VerifyExpectation.ComparisonOp"/> and its left operand is the
/// subject application the row's inputs make (ADR-0012's <c>it(args)</c>). So
/// <see cref="ScalarArithmeticAnalyzer"/> and
/// <see cref="TemporalArithmeticAnalyzer"/>, which walk
/// <see cref="BinaryExpr"/> sites, never see it — which is why a row needed a
/// rule of its own at all.</para>
///
/// <para>What that rule must NOT be is a second answer. Every earlier form of it
/// was: an orderless set of one name, then one of the two operator tables, then
/// a literal-only reading of the comparand — each a copy of the question, each
/// wrong one coordinate away from where it was last corrected. This rule now
/// answers nothing itself. It builds the <c>BinaryExpr</c> the row's `where`
/// twin would be and calls the semantic owners, so the two spellings of one
/// claim cannot disagree, and a widening of any table reaches a row for free.</para>
///
/// <para>The diagnostic is therefore the owner's: TRULIC2117 for a governed
/// scalar pair, TRULIC2107 for a temporal one, or TRULIC2126 for a nonscalar
/// pair. A row no longer has a code of its own.</para>
/// </summary>
public static class ComparisonOperatorAnalyzer
{
    /// <summary>
    /// Analyze <paramref name="module"/>'s verify / proof / conjecture rows.
    /// <paramref name="allModules"/> is the import closure the lowered
    /// comparison resolves its names through — the same closure
    /// <see cref="ScalarArithmeticAnalyzer"/> builds, so an imported alias reads
    /// identically on both spellings of a claim.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successType = ExternContracts.GetSuccessType(fn);
            var success = successType.Name;

            foreach (var block in fn.VerifyBlocks)
                CheckRows(
                    block.Assertions, ClaimRowComparison.Scope(success, [], fn, null),
                    ClaimRowComparison.Types(successType, [], fn, null), analysis, diagnostics);
            foreach (var block in fn.ProofBlocks)
                CheckRows(
                    block.Assertions, ClaimRowComparison.Scope(success, block.Bindings, fn, ClaimKind.Proof),
                    ClaimRowComparison.Types(successType, block.Bindings, fn, ClaimKind.Proof),
                    analysis, diagnostics);
            foreach (var block in fn.ConjectureBlocks)
                CheckRows(
                    block.Assertions, ClaimRowComparison.Scope(success, block.Bindings, fn, ClaimKind.Conjecture),
                    ClaimRowComparison.Types(successType, block.Bindings, fn, ClaimKind.Conjecture),
                    analysis, diagnostics);
        }

        return diagnostics;
    }

    private static void CheckRows(
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            if (!ExpressionTypes.IsOrderingOperator(assertion.Expected.ComparisonOp)) continue;
            if (assertion.Expected.EqualityValue is null) continue;

            var comparison = ClaimRowComparison.Lower(assertion);

            TemporalArithmeticAnalyzer.CheckBinary(comparison, scope, analysis, diagnostics);
            ScalarArithmeticAnalyzer.CheckBinary(comparison, scope, analysis, diagnostics);
            OrderabilityAnalyzer.CheckRelation(comparison, scope, types, analysis, diagnostics);
        }
    }

}
