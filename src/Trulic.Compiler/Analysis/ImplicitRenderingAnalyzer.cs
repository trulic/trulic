using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses <c>String + T</c> for every <c>T</c> that is not itself a
/// <c>String</c> — the rendering half of the ADR "Host instants must carry
/// their own offset".
///
/// <para><c>s.Label + s.At</c> type-checks and emits
/// <c>checked(s.Label + s.At)</c>, which C# resolves to an implicit
/// <c>ToString()</c> on the right operand under the AMBIENT CULTURE. Measured
/// over seven cultures, one instant renders seven ways, in three different
/// calendars; a <c>Decimal</c> renders five ways and an <c>Integer</c> four.
/// So a <c>pure</c> function returned a machine-dependent answer — the culture
/// axis #471 closed, reached by a path that issue never covered, plus the
/// offset axis this ADR closes.</para>
///
/// <para>The rule is stated over the MECHANISM, not over the culture-sensitive
/// types. An implicit <c>ToString()</c> picks a format the domain never chose,
/// which is the same fault as reading a zone the value never carried, and that
/// fault does not depend on which type is on the right. A list of
/// culture-sensitive types would also be a gate needing manual extension. The
/// §3.1 table still names <c>Money</c> with no ABI row.
/// <c>Duration</c> gaining one (#675) is exactly the day an enumerated list
/// would have missed. <c>Boolean</c>, <c>Uuid</c> and <c>Bytes</c> render the same text
/// in every culture and are refused anyway: <c>"True"</c> and
/// <c>"System.Byte[]"</c> are still formats the domain never chose.</para>
///
/// <para>Positive determination on BOTH operands, in both directions. The rule
/// fires only when one side resolves to base <c>String</c> and the other
/// resolves to a base that is not <c>String</c>. An operand the binder cannot
/// type declines, because over-fire is the expensive failure for a
/// non-overridable error.</para>
/// </summary>
public static class ImplicitRenderingAnalyzer
{
    /// <summary>
    /// Walks every expression <see cref="ExpressionRootEnumerator"/> enumerates
    /// — the executable roots PLUS <c>verify</c> / <c>proof</c> /
    /// <c>conjecture</c> rows, <c>example</c> values and <c>@Tag(…)</c>
    /// arguments — because the question is "what text will be lowered", and
    /// <c>ManifestEmitter</c> / <c>ShapeEmitter</c> / <c>CommonEmitter</c> lower
    /// all three through the same <c>ExpressionEmitter</c> as a function body.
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
        if (roots.Count == 0)
            return diagnostics;

        foreach (var root in roots)
        {
            foreach (var site in BoundSites.Collect(root, analysis, static n => n is BinaryExpr { Operator: "+" }))
            {
                if (site.Node is BinaryExpr concat)
                    Check(concat, site.Scope, analysis, diagnostics);
            }
        }

        return diagnostics;
    }

    private static void Check(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var left = BaseTypeOf(node.Left, scope, analysis);
        var right = BaseTypeOf(node.Right, scope, analysis);
        if (left is null || right is null)
            return;

        var leftIsText = string.Equals(left, "String", System.StringComparison.Ordinal);
        var rightIsText = string.Equals(right, "String", System.StringComparison.Ordinal);
        if (leftIsText == rightIsText)
            return;

        var rendered = leftIsText ? right : left;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ImplicitRendering,
            $"`String + {rendered}` renders the `{rendered}` with a format the domain never chose. " +
            "The emitted concatenation calls the host's `ToString()` under the ambient culture, so " +
            "one value produces different text on different machines. Concatenate `String` with " +
            "`String`, and state the format where the text is built.",
            DiagnosticSeverity.Error,
            node.Location));
    }

    /// <summary>
    /// The declared type of an operand reduced to its primitive base, or null
    /// when the binder cannot type it. Reducing through the alias chain is what
    /// makes <c>type Email: String</c> concatenate with a <c>String</c>: an
    /// alias renames its base, it does not change how the value renders.
    /// </summary>
    private static string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var declared = ExpressionTypes.ResolveDeclaredType(node, scope, analysis);
        return declared is null ? null : analysis.ResolveBaseTypeName(declared);
    }
}
