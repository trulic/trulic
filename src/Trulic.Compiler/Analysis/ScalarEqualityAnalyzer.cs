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
/// <para>Positive determination on BOTH operands. An untyped or non-governed
/// side declines, because over-fire is the expensive failure for a
/// non-overridable error.</para>
/// </summary>
public static class ScalarEqualityAnalyzer
{
    private static readonly HashSet<string> Operators =
        new(System.StringComparer.Ordinal) { "==", "!=" };

    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates.
    /// That is the executable roots PLUS the <c>verify</c> / <c>proof</c> /
    /// <c>conjecture</c> rows, <c>example</c> values and <c>@Tag(…)</c>
    /// arguments. The question is "what text will be lowered".
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (allModules is null) throw new System.ArgumentNullException(nameof(allModules));

        var diagnostics = new List<Diagnostic>();
        var roots = ExpressionRootEnumerator.Enumerate(module).ToList();
        if (roots.Count == 0)
            return diagnostics;

        var analysis = ModuleAnalysis.Build(module, allModules);
        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(
                root.Node, root.Scope, analysis, [], IsCandidate))
            {
                if (site.Node is BinaryExpr binary)
                    Check(binary, site.Scope, analysis, diagnostics);
            }
        }

        return diagnostics;
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr binary && Operators.Contains(binary.Operator);

    private static void Check(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var (left, right) = ExpressionTypes.OperandBaseTypes(node, scope, analysis);
        if (!ScalarSlotFit.Governs(left, right))
            return;
        if (ScalarSlotFit.EqualityAccepts(left!, right!))
            return;

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.MismatchedScalarEquality,
            $"`{left} {node.Operator} {right}` is not an equality this language defines. "
            + $"`{left}` and `{right}` are nominally distinct — compare two values of one "
            + "declared base, or widen into one typed slot / annotated `let` first.",
            DiagnosticSeverity.Error,
            node.Location));
    }
}
