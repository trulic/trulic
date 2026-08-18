using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A window times a whole count, and the C# it lowers to (#796, ADR-0029).
/// The single owner of that lowering.
/// <para>
/// The host makes the obvious spelling wrong. C# converts a <c>long</c> to a
/// <c>double</c> without a cast, and <c>TimeSpan</c> defines
/// <c>operator *(TimeSpan, double)</c>. So <c>d * n</c> would compile and drop
/// ticks past 2^53. The lowering multiplies TICKS under <c>checked</c>. The
/// product is then exact, and an overflow throws.
/// </para>
/// <para>
/// The lowering depends on the operand TYPES, and the emitter resolves no
/// names. So the analysis tier answers, exactly as it does for a time
/// component. <c>DurationEmitRuleTests</c> executes the emitted C# at a
/// magnitude a <c>double</c> cannot hold.
/// </para>
/// </summary>
public static class TemporalScaling
{
    /// <summary><c>{0}</c> is the window and <c>{1}</c> is the count.</summary>
    private const string Shape =
        "System.TimeSpan.FromTicks(checked(({0}).Ticks * ({1})))";

    /// <summary>
    /// Every window-scaling site in <paramref name="module"/>. It reads every
    /// expression <see cref="ExpressionRootEnumerator"/> enumerates: the
    /// executable roots PLUS the <c>verify</c> / <c>proof</c> /
    /// <c>conjecture</c> rows, <c>example</c> values and <c>@Tag(…)</c>
    /// arguments. The question is "what text will be lowered".
    /// </summary>
    internal static IReadOnlyDictionary<TemporalMembers.Site, string> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<TemporalMembers.Site, string>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(
                root.Node, root.Scope, analysis, [], IsCandidate))
            {
                var binary = (BinaryExpr)site.Node;
                var (left, right) = ExpressionTypes.OperandBaseTypes(
                    binary, site.Scope, analysis);
                if (ExpressionTypes.ClassifyTemporalArithmetic("*", left, right)
                    is not { IsTemporal: true, Result: "Duration" })
                {
                    continue;
                }
                // The window is whichever operand is the `Duration`. The count
                // is the other one, and the format string names the window
                // first.
                shapes[new TemporalMembers.Site(binary.Location, binary.End, 0)] =
                    left == "Duration" ? Shape : Swapped;
            }
        }
        return shapes;
    }

    /// <summary>The same lowering with the count written first.</summary>
    private const string Swapped =
        "System.TimeSpan.FromTicks(checked(({1}).Ticks * ({0})))";

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr { Operator: "*" };
}
