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
                    var before = diagnostics.Count;
                    CheckBinary(
                        binary, site.Scope, analysis, diagnostics,
                        ExpressionTypes.SiteTypes.Of(site));
                    if (diagnostics.Count == before)
                        CheckAggregate(binary, site, analysis, diagnostics);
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
    private static ExpressionTypes.SiteTypes SubjectSite(TypeRef subject) =>
        new(
            new Dictionary<string, TypeRef>(System.StringComparer.Ordinal)
            {
                [ClaimRowComparison.SubjectBinding] = subject,
            },
            null,
            null);

    private static void CheckAssertions(
        IReadOnlyList<VerifyAssertion> assertions,
        IReadOnlyDictionary<string, string> scope,
        ClaimKind? kind,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        ExpressionTypes.SiteTypes subject)
    {
        foreach (var assertion in assertions)
        {
            var expected = assertion.Expected;
            if (!Operators.Contains(expected.ComparisonOp))
                continue;
            if (expected.EqualityValue is null)
                continue;
            CheckBinary(
                ClaimRowComparison.Lower(assertion), scope, analysis, diagnostics, subject,
                checkAliasOwner: ClaimRowComparison.DispatchesAliasOwner(
                    assertion, kind, scope, analysis));
        }
    }

    private static void CheckBinary(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        ExpressionTypes.SiteTypes site,
        bool checkAliasOwner = false)
    {
        // The bound types a `Some(<literal>)` payload is read against (#970):
        // a body site carries its own, and a lowered row carries its subject.
        var (left, right) = ExpressionTypes.OperandBaseTypes(
            node, scope, site.Types, site.BoundTypes, analysis, site.Binders);
        // A payload the element's host type cannot hold is refused before
        // any other reading (#1160): the payload is converted to the element,
        // where a bare `b == 300` compares two values.
        if (OptionPayloadOutsideElementRange(node, scope, site, analysis) is { } outside)
        {
            // The element's base is a built-in the article table knows; a
            // declared element is named without one (`ScalarSlotFit.Describe`).
            var article = ScalarSlotFit.ArticleFor(outside.ElementBase) ?? "a";
            var holds = string.Equals(outside.Element, outside.ElementBase, System.StringComparison.Ordinal)
                ? $"{article} `{outside.ElementBase}` holds {outside.Range}"
                : $"`{outside.Element}` is {article} `{outside.ElementBase}`, which holds {outside.Range}";
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.OptionPayloadOutsideElementRange,
                $"`{Spelling(outside.Payload, outside.Depth)}` is compared with "
                + $"`{outside.Compared}`; {holds}, so the payload cannot fill it. "
                + "Write a payload in that range.",
                DiagnosticSeverity.Error,
                node.Location));
            return;
        }
        var leftDeclared = ExpressionTypes.TypeNameOf(node.Left, scope, analysis);
        var rightDeclared = ExpressionTypes.TypeNameOf(node.Right, scope, analysis);
        if (checkAliasOwner)
            AliasMixingAnalyzer.CheckComparison(node, scope, site, analysis, diagnostics);
        CheckPair(
            left, right, node.Operator, node.Location,
            leftDeclared, rightDeclared, analysis, diagnostics);
    }

    /// <summary>
    /// The <c>Some(&lt;constant&gt;)</c> payload of <paramref name="node"/>
    /// that the compared element's host type cannot hold, with the element,
    /// its base and the range it holds (#1160); <c>null</c> where there is no
    /// such payload or it fits. The alias rule declines a payload this names,
    /// so a site reports the one refusal: the payload cannot be built at all.
    /// </summary>
    internal static (AstNode Payload, int Depth, string Compared, string Element, string ElementBase, string Range)?
        OptionPayloadOutsideElementRange(
            BinaryExpr node,
            IReadOnlyDictionary<string, string> scope,
            ExpressionTypes.SiteTypes site,
            ModuleAnalysis analysis) =>
        ExpressionTypes.OptionPayloadConstant(node, scope, site, analysis) is { } payload
        && TransitionAnalyzer.LiteralOutsideHostRange(
            payload.ElementBase, payload.Payload, out var range)
            ? (payload.Payload, payload.Depth, payload.Compared, payload.Element, payload.ElementBase, range)
            : null;

    /// <summary>The operand as written: the payload, sign included, in its
    /// <c>Some</c> layers. The range reader admits a literal or a signed
    /// literal only.</summary>
    private static string Spelling(AstNode payload, int depth)
    {
        var inner = payload switch
        {
            UnaryExpr { Operand: LiteralExpr lit } u => u.Operator + lit.RawValue,
            LiteralExpr lit => lit.RawValue,
            _ => "…",
        };
        for (var layer = 0; layer < depth; layer++)
            inner = $"Some({inner})";
        return inner;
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

    /// <summary>
    /// An equality of an aggregate, a container or a map's entry, with a
    /// governed scalar (#1143). The aggregate is named by its bound type
    /// (<see cref="ExpressionTypes.ArithmeticOperand"/>), because a name-keyed
    /// scope names no entry. Both sides must be determined, and a literal is
    /// the scalar it spells: it takes no aggregate's type. A rule that judges
    /// an aggregate operand cites this method.
    /// </summary>
    private static void CheckAggregate(
        BinaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        // An arithmetic operand is typed by a guess when one of its own
        // operands has no type, and the arithmetic rules judge it. A
        // comparison or a logical operator gives a `Boolean`.
        if (IsArithmetic(node.Left) || IsArithmetic(node.Right)) return;
        var left = Operand(node.Left);
        var right = Operand(node.Right);
        if (left is null || right is null) return;
        var leftAggregate = ExpressionTypes.IsAggregateName(left);
        if (leftAggregate == ExpressionTypes.IsAggregateName(right)) return;
        var scalar = leftAggregate ? right : left;
        if (!ScalarSlotFit.Governs(scalar, scalar)) return;

        // The message names an alias the author wrote, such as `Money` or
        // `Tags`, not its base.
        left = AliasName(node.Left) ?? left;
        right = AliasName(node.Right) ?? right;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"{ScalarSlotFit.Operation(node.Operator, left, right)} is not an equality this language "
            + "defines. " + ScalarSlotFit.Capitalised(ScalarSlotFit.EqualityRemedy(left, right)) + ".",
            DiagnosticSeverity.Error,
            node.Location));

        string? AliasName(AstNode operand) =>
            ExpressionTypes.ResolveBoundType(
                operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is
            { Identity: BoundTypeIdentity.Declared } bound
            && ExpressionTypes.NameHere(bound, operand, analysis) is { } name
            && analysis.IsAliasName(name)
                ? name
                : null;

        static bool IsArithmetic(AstNode operand) =>
            operand is BinaryExpr { Operator: "+" or "-" or "*" or "/" or "%" };

        string? Operand(AstNode operand) => operand switch
        {
            LiteralExpr { Kind: LiteralKind.String } => "String",
            LiteralExpr { Kind: LiteralKind.Integer } => "Integer",
            LiteralExpr { Kind: LiteralKind.Decimal } => "Decimal",
            LiteralExpr { Kind: LiteralKind.Boolean } => "Boolean",
            _ => ExpressionTypes.ArithmeticOperand(operand, site, analysis),
        };
    }

}
