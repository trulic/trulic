using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Two <c>String</c> values ordered against each other, and the C# it lowers
/// to (§3.1.2). The single owner of that lowering.
/// <para>
/// The host makes the obvious spelling wrong in the other direction from a
/// window scaling: C# defines no <c>&lt;</c> over <c>string</c> at all, so
/// <c>a &lt; b</c> is CS0019 on a program the reference documents (#907).
/// The lowering is <c>string.CompareOrdinal</c>, nothing culture-aware, and
/// the same comparator the emitted wrapper of a constrained alias over
/// <c>String</c> orders by (<c>TypeEmitter</c>), so the two spellings agree.
/// It orders by UTF-16 code unit; §3.1.2 promises code points, which differ
/// from it only outside the Basic Multilingual Plane, and #896 has decided
/// for code points. That change lands in this shape and the alias wrapper
/// together — neither is the single owner of the comparator yet.
/// </para>
/// <para>
/// The lowering depends on the operand TYPES, and the emitter resolves no
/// names. So the analysis tier answers, through the same site map a time
/// component and a window scaling use. A constrained alias over
/// <c>String</c> is not this collector's: its wrapper carries ordinal
/// comparison operators of its own, and the pair it forms with a bare
/// <c>String</c> is the alias rules' question.
/// </para>
/// </summary>
public static class StringOrdering
{
    /// <summary>
    /// Every site in <paramref name="module"/> where two bare <c>String</c>
    /// operands meet at an ordering operator, keyed the way the emitter asks,
    /// with the shape each lowers to. Reads every expression
    /// <see cref="ExpressionRootEnumerator"/> enumerates, because the question
    /// is "what text will be lowered".
    /// </summary>
    internal static IReadOnlyDictionary<TemporalMembers.Site, string> Collect(
        ModuleDecl module, ModuleAnalysis analysis)
    {
        var shapes = new Dictionary<TemporalMembers.Site, string>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsCandidate))
            {
                var binary = (BinaryExpr)site.Node;
                if (!IsBareString(binary.Left, site.Scope, analysis)
                    || !IsBareString(binary.Right, site.Scope, analysis))
                {
                    continue;
                }
                shapes[new TemporalMembers.Site(binary.Location, binary.End, 0)] =
                    $"(string.CompareOrdinal({{0}}, {{1}}) {binary.Operator} 0)";
            }
        }
        return shapes;
    }

    /// <summary>
    /// A bare <c>String</c> operand: one declared as <c>String</c> itself, or a
    /// string literal, which denotes one. An alias over <c>String</c> declares
    /// its own name and is left to its wrapper's operators.
    /// </summary>
    private static bool IsBareString(
        AstNode operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        operand is LiteralExpr { Kind: LiteralKind.String }
        || ExpressionTypes.ResolveDeclaredType(operand, scope, analysis) == "String";

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr { Operator: "<" or "<=" or ">" or ">=" };
}
