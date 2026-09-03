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
/// The lowering is <see cref="Runtime.TrulicOrdering"/>, the one comparison
/// every emitted ordering site calls — the emitted wrapper of a constrained
/// alias over <c>String</c> orders by it too (<c>TypeEmitter</c>), so the two
/// spellings agree by construction rather than by two copies of one rule.
/// </para>
/// <para>
/// The lowering depends on the operand TYPES, and the emitter resolves no
/// names. So the analysis tier answers, through the same site map a time
/// component and a window scaling use. The collector reads the REWRITTEN
/// tree, the one the emitter lowers: a constrained alias against a literal
/// arrives here already unwrapped to its text
/// (<c>UfcsRewriter.UnwrapAliasComparisonOperands</c>), and an alias against
/// the same alias does not arrive at all, because that pair keeps the
/// wrapper's own operators.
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
                if (!LowersToText(binary.Left, site.Scope, analysis)
                    || !LowersToText(binary.Right, site.Scope, analysis))
                {
                    continue;
                }
                shapes[new TemporalMembers.Site(binary.Location, binary.End, 0)] =
                    $"({CodeGen.CommonEmitter.OrderingCall(null, "{0}", "{1}")} {binary.Operator} 0)";
            }
        }
        return shapes;
    }

    /// <summary>
    /// An operand the emitter lowers to text: one declared as <c>String</c>
    /// itself, a string literal, which denotes one, or the <c>.Value</c>
    /// unwrap the code-gen rewriter has already put on an alias over
    /// <c>String</c> (#907). The unwrap is READ off the tree, never predicted:
    /// an alias the rewriter left whole keeps its own comparison operators,
    /// and this collector must not claim that site.
    /// <para>
    /// The rewriter writes ONE <c>.Value</c> per alias hop, so the hops are
    /// counted and the chain is resolved by that many. A count short of the
    /// chain names an intermediate WRAPPER rather than text
    /// (<c>Sku.Value</c> is a <c>Mid</c> when <c>Sku</c> is an alias over
    /// <c>Mid</c>), and claiming it would emit a comparison of a wrapper
    /// against a string.
    /// </para>
    /// <para>
    /// A <c>.Value</c> is counted only where the object it reads is an ALIAS.
    /// A shape may declare a field called <c>Value</c>, and an alias-typed one
    /// carries the rewriter's unwrap on top of it —
    /// <c>listing.Value.Value</c> is one authored field and one unwrap. The
    /// walk stops at the field, because the type that answers is the field's.
    /// </para>
    /// <para>
    /// An object the binder cannot type keeps the walk going, and claims
    /// nothing: the HEAD carries the positive determination, and it must
    /// resolve to an alias whose chain reaches <c>String</c> in exactly the
    /// hops counted. An operand whose head does not resolve — a call this
    /// tier cannot type, a poisoned name — declines.
    /// </para>
    /// </summary>
    private static bool LowersToText(
        AstNode operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (operand is LiteralExpr { Kind: LiteralKind.String }) return true;
        if (ExpressionTypes.ResolveDeclaredType(operand, scope, analysis) == "String") return true;

        var hops = 0;
        var node = operand;
        while (node is MemberAccessExpr { MemberName: "Value" } unwrap)
        {
            var objectType = ExpressionTypes.ResolveDeclaredType(unwrap.Object, scope, analysis);
            if (objectType is not null && !analysis.IsAliasName(objectType)) break;
            node = unwrap.Object;
            hops++;
        }
        if (hops == 0) return false;
        return ExpressionTypes.ResolveDeclaredType(node, scope, analysis) is { } declared
            && analysis.IsAliasName(declared)
            && analysis.ResolveBaseTypeName(declared, hops) == "String";
    }

    private static bool IsCandidate(AstNode node) =>
        node is BinaryExpr { Operator: "<" or "<=" or ">" or ">=" };
}
