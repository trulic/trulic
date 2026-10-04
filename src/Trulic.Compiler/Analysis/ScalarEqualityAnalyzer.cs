using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using PayloadSite = (System.Collections.Generic.IReadOnlyDictionary<string, Trulic.Compiler.Ast.TypeRef> Types,
    System.Collections.Generic.IReadOnlyDictionary<string, Trulic.Compiler.Analysis.BoundType> BoundTypes,
    System.Collections.Generic.ISet<string> Binders);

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

    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates,
    /// plus each verify-shaped row's own equality expectation against the
    /// subject's success type.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();

        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                if (site.Node is BinaryExpr binary)
                {
                    CheckBinary(
                        binary, site.Scope, analysis, diagnostics,
                        payloadSite: (site.Types, site.BoundTypes, site.Binders));
                }
            }
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successType = ExternContracts.GetSuccessType(fn);
            var success = successType.Name;
            var subject = SubjectSite(successType);
            foreach (var block in fn.VerifyBlocks)
                CheckAssertions(
                    block.Assertions, ClaimRowComparison.Scope(success, [], fn, null), null,
                    analysis, diagnostics, subject);
            foreach (var block in fn.ConjectureBlocks)
                CheckAssertions(
                    block.Assertions,
                    ClaimRowComparison.Scope(success, block.Bindings, fn, ClaimKind.Conjecture),
                    ClaimKind.Conjecture,
                    analysis, diagnostics, subject);
            foreach (var block in fn.ProofBlocks)
                CheckAssertions(
                    block.Assertions,
                    ClaimRowComparison.Scope(success, block.Bindings, fn, ClaimKind.Proof),
                    ClaimKind.Proof,
                    analysis, diagnostics, subject);
        }

        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            var scope = new Dictionary<string, string>(System.StringComparer.Ordinal)
            {
                [ClaimRowComparison.SubjectBinding] = alias.BaseType.Name,
            };
            foreach (var block in alias.VerifyBlocks)
                CheckAssertions(
                    block.Assertions, scope, null, analysis, diagnostics,
                    SubjectSite(alias.BaseType));
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator);

    /// <summary>The row subject's declared type, by the binding a lowered row
    /// names it with, so a <c>Some(&lt;literal&gt;)</c> expectation has an
    /// element to read (#970). A name-keyed scope carries <c>Option</c> alone.</summary>
    private static PayloadSite SubjectSite(TypeRef subject) =>
        (new Dictionary<string, TypeRef>(System.StringComparer.Ordinal)
            {
                [ClaimRowComparison.SubjectBinding] = subject,
            },
            new Dictionary<string, BoundType>(System.StringComparer.Ordinal),
            new HashSet<string>(System.StringComparer.Ordinal));

    private static void CheckAssertions(
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyDictionary<string, string> scope,
        ClaimKind? kind,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        PayloadSite subject)
    {
        foreach (var assertion in assertions)
        {
            var expected = assertion.Expected;
            if (!Operators.Contains(expected.ComparisonOp))
                continue;
            if (expected.EqualityValue is null)
                continue;
            CheckBinary(
                ClaimRowComparison.Lower(assertion), scope, analysis, diagnostics,
                checkAliasOwner: ClaimRowComparison.DispatchesAliasOwner(
                    assertion, kind, scope, analysis),
                payloadSite: subject);
        }
    }

    private static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        bool checkAliasOwner = false,
        PayloadSite? payloadSite = null)
    {
        // The bound types a `Some(<literal>)` payload is read against (#970):
        // a body site carries its own, and a lowered row carries its subject.
        var (left, right) = payloadSite is { } site
            ? ExpressionTypes.OperandBaseTypes(
                node, scope, site.Types, site.BoundTypes, analysis, site.Binders)
            : ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        var leftDeclared = ExpressionTypes.ResolveDeclaredType(node.Left, scope, analysis);
        var rightDeclared = ExpressionTypes.ResolveDeclaredType(node.Right, scope, analysis);
        if (checkAliasOwner)
            AliasMixingAnalyzer.CheckComparison(node, scope, analysis, diagnostics);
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
        if (AliasMixingAnalyzer.OwnsDistinctAliasComparison(
            leftDeclared, rightDeclared, analysis))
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

}
