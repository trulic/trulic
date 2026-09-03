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
/// twin would be and calls both owners, so the two spellings of one claim
/// cannot disagree, and a widening of either table reaches a row for free.</para>
///
/// <para>The diagnostic is therefore the owner's: TRULIC2117 for a governed
/// scalar pair, TRULIC2107 for a temporal one. A row no longer has a code of its
/// own.</para>
/// </summary>
public static class ComparisonOperatorAnalyzer
{
    private static readonly HashSet<string> OrderingOperators =
        new(System.StringComparer.Ordinal) { "<", "<=", ">", ">=" };

    /// <summary>
    /// Analyze <paramref name="module"/>'s verify / proof / conjecture rows.
    /// <paramref name="allModules"/> is the import closure the lowered
    /// comparison resolves its names through — the same closure
    /// <see cref="ScalarArithmeticAnalyzer"/> builds, so an imported alias reads
    /// identically on both spellings of a claim.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var analysis = ModuleAnalysis.Build(module, allModules);

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var success = ExternContracts.GetSuccessType(fn).Name;

            foreach (var block in fn.VerifyBlocks)
                CheckRows(block.Assertions, Scope(success, [], fn, null), analysis, diagnostics);
            foreach (var block in fn.ProofBlocks)
                CheckRows(
                    block.Assertions, Scope(success, block.Bindings, fn, ClaimKind.Proof),
                    analysis, diagnostics);
            foreach (var block in fn.ConjectureBlocks)
                CheckRows(
                    block.Assertions, Scope(success, block.Bindings, fn, ClaimKind.Conjecture),
                    analysis, diagnostics);
        }

        return diagnostics;
    }

    private static void CheckRows(
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            if (!OrderingOperators.Contains(assertion.Expected.ComparisonOp)) continue;
            if (assertion.Expected.EqualityValue is not { } expected) continue;

            var comparison = new BinaryExpr(
                Subject(assertion),
                assertion.Expected.ComparisonOp,
                expected,
                assertion.Location);

            TemporalArithmeticAnalyzer.CheckBinary(comparison, scope, analysis, diagnostics);
            ScalarArithmeticAnalyzer.CheckBinary(comparison, scope, analysis, diagnostics);
        }
    }

    /// <summary>
    /// The name the row's subject is bound under while its comparison is typed.
    /// <c>!</c> is not an identifier character, so no source binding can collide
    /// with it — the same guard <c>SmtExprEncoder.TimeLiteralPrefix</c> uses.
    /// </summary>
    private const string SubjectBinding = "it!";

    /// <summary>
    /// The row's left operand is the subject applied to the row's inputs, which
    /// is what <c>(args)</c> and the explicit <c>it(args)</c> spell (ADR-0012).
    /// Its type is the one the DECLARATION gives, so it is bound into the scope
    /// rather than resolved from a synthesized call.
    /// <para>
    /// A call would re-ask a question the declaration already answers, and
    /// answer it less often: <c>CallReturnTypeName</c> declines an <c>extern</c>
    /// and a <c>rejects</c>-bearing callee, whose call is Result-shaped at a
    /// handling <c>match</c>. A row is not that position — it compares the
    /// SUCCESS value — so declining there would drop the case this rule was
    /// built for (#404: an ordering over a <c>Bytes</c> from an extern).
    /// </para>
    /// </summary>
    private static IdentifierExpr Subject(VerifyAssertion assertion) =>
        new IdentifierExpr(SubjectBinding, assertion.Location);

    /// <summary>
    /// The scope a row's comparison is typed in: its subject, over the scope the
    /// claim itself binds.
    /// <para>
    /// <see cref="ExpressionRootEnumerator.ClaimScope"/> owns the second half
    /// and this rule must not restate it — a copy that seeded only the
    /// <c>forall</c> bindings could not type a row whose comparand is an
    /// unquantified parameter, which a `proof` sees and its `where` twin reads
    /// (#908). A <c>verify</c> block quantifies nothing and binds nothing, so
    /// its rows carry the subject alone.
    /// </para>
    /// </summary>
    private static Dictionary<string, string> Scope(
        string success, IReadOnlyList<ForallBinding> bindings, FunctionDecl fn, ClaimKind? kind)
    {
        var scope = kind is { } claim
            ? ExpressionRootEnumerator.ClaimScope(bindings, fn, claim).Scope
            : new Dictionary<string, string>(System.StringComparer.Ordinal);
        scope[SubjectBinding] = success;
        return scope;
    }

}
