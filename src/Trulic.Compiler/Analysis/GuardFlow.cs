using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class GuardFlow
{
    internal abstract class Visitor
    {
        public abstract void Node(AstNode node, IReadOnlyList<AstNode> facts);

        public virtual void Pattern(AstNode node, IReadOnlyList<AstNode> facts) { }

        public virtual IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) => [];
    }

    internal static void Walk(AstNode root, IReadOnlyList<AstNode> entryFacts, Visitor visitor)
    {
        if (root is Block block)
            WalkBlock(block, entryFacts, visitor);
        else
            WalkExpr(root, entryFacts, visitor);
    }

    /// <summary>Whether the entry guards of <paramref name="root"/> read <c>self.Field</c> as the field
    /// <c>Field</c>: they do where no <c>self</c> is in scope, and the host's fields are in scope by name
    /// (<see cref="SelfFieldReads"/>).</summary>
    internal static bool EntryGuardsReadSelfFieldsByName(ExpressionRoot root) => !root.Scope.ContainsKey("self");

    /// <summary>The facts the guards of the code root of <paramref name="expressionRoot"/> state on entry, as
    /// written. Where <see cref="EntryGuardsReadSelfFieldsByName"/> holds, a fact that reads <c>self.Field</c>
    /// states it of the field <c>Field</c>.</summary>
    internal static IReadOnlyList<AstNode> EntryGuards(
        ExpressionRoot expressionRoot, IReadOnlyList<CodeRoot> codeRoots)
    {
        foreach (var root in codeRoots)
        {
            if (!ReferenceEquals(root.Node, expressionRoot.Node)) continue;
            var facts = new List<AstNode>();
            foreach (var guard in root.InitialGuards)
                facts.AddRange(guard.Negated ? FactsOfNegated(guard.Node) : FactsOf(guard.Node));
            return facts;
        }
        return System.Array.Empty<AstNode>();
    }

    private static void WalkBlock(
        Block block, IReadOnlyList<AstNode> facts, Visitor visitor)
    {
        // `facts` accumulates as diverging guards narrow the remaining statements.
        var current = new List<AstNode>(facts);
        foreach (var stmt in block.Statements)
        {
            if (!WalkStatement(stmt, current, visitor))
                foreach (var child in AstWalk.EvaluatedChildren(stmt))
                    WalkExpr(child, current, visitor);

            if (stmt is IfStatement { ElseBlock: null } guard && Diverges(guard.ThenBlock))
                current.AddRange(FactsOfNegated(guard.Condition));

            if (stmt is LetStatement let)
            {
                var bound = visitor.Bound(let, current).ToList();
                current = new List<AstNode>(DropShadowed(current, new[] { let.Name }));
                current.AddRange(bound);
            }
        }

        if (block.TrailingExpr is not null)
            WalkExpr(block.TrailingExpr, current, visitor);
    }

    private static bool WalkStatement(
        AstNode stmt, IReadOnlyList<AstNode> facts, Visitor visitor)
    {
        switch (stmt)
        {
            case LetStatement let:
                WalkExpr(let.Value, facts, visitor);
                break;
            case ReturnStatement ret:
                WalkExpr(ret.Value, facts, visitor);
                break;
            case RejectStatement rej:
                WalkExpr(rej.Error, facts, visitor);
                break;
            case EmitStatement emit:
                WalkExpr(emit.Event, facts, visitor);
                break;
            case ExprStatement es:
                WalkExpr(es.Expression, facts, visitor);
                break;
            case IfStatement ifs:
                WalkExpr(ifs.Condition, facts, visitor);
                WalkBlock(ifs.ThenBlock, Concat(facts, FactsOf(ifs.Condition)), visitor);
                if (ifs.ElseBlock is { } elseBlock)
                    WalkBlock(elseBlock, Concat(facts, FactsOfNegated(ifs.Condition)), visitor);
                break;
            default:
                return false;
        }
        return true;
    }

    private static void WalkExpr(
        AstNode node, IReadOnlyList<AstNode> facts, Visitor visitor)
    {
        switch (node)
        {
            case IfExpr ife:
                WalkExpr(ife.Condition, facts, visitor);
                WalkExpr(ife.ThenBranch, Concat(facts, FactsOf(ife.Condition)), visitor);
                WalkExpr(ife.ElseBranch, Concat(facts, FactsOfNegated(ife.Condition)), visitor);
                break;
            case Block block:
                WalkBlock(block, facts, visitor);
                break;
            default:
                if (WalkStatement(node, facts, visitor))
                    break;
                foreach (var child in AstWalk.EvaluatedChildren(node))
                    WalkExpr(child, FactsEntering(node, child, facts), visitor);
                foreach (var pattern in AstWalk.PatternChildren(node))
                    WalkPattern(pattern, facts, visitor);
                break;
        }
        visitor.Node(node, facts);
    }

    private static void WalkPattern(AstNode pattern, IReadOnlyList<AstNode> facts, Visitor visitor)
    {
        foreach (var node in PatternDescend(pattern))
            visitor.Pattern(node, facts);
    }

    private static IEnumerable<AstNode> PatternDescend(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var deeper in PatternDescend(child))
                yield return deeper;
    }

    private static bool IsConjunction(string op) => op == "&&";

    private static bool IsDisjunction(string op) => op == "||";

    internal static IReadOnlyList<AstNode> FactsOf(AstNode cond) => cond switch
    {
        BinaryExpr bin when IsConjunction(bin.Operator) =>
            FactsOf(bin.Left).Concat(FactsOf(bin.Right)).ToList(),
        UnaryExpr { Operator: "!" } not => FactsOfNegated(not.Operand),
        // A disjunction asserts neither side on its own.
        BinaryExpr bin when IsDisjunction(bin.Operator) => System.Array.Empty<AstNode>(),
        _ => new[] { cond },
    };

    private static IReadOnlyList<AstNode> FactsOfNegated(AstNode cond) => cond switch
    {
        BinaryExpr cmp when Flip(cmp.Operator) is { } flipped =>
            new AstNode[] { cmp with { Operator = flipped } },
        UnaryExpr { Operator: "!" } not => FactsOf(not.Operand),
        // !(a || b) ≡ !a && !b — both negations hold.
        BinaryExpr bin when IsDisjunction(bin.Operator) =>
            FactsOfNegated(bin.Left).Concat(FactsOfNegated(bin.Right)).ToList(),
        // !(a && b) ≡ !a || !b — a disjunction, nothing asserted.
        _ => System.Array.Empty<AstNode>(),
    };

    private static string? Flip(string op) => op switch
    {
        ">=" => "<",
        ">" => "<=",
        "<" => ">=",
        "<=" => ">",
        "==" => "!=",
        "!=" => "==",
        _ => null,
    };

    private static bool Diverges(Block block)
    {
        if (block.TrailingExpr is not null)
            return false; // a trailing expression is the block's value: it falls through.
        if (block.Statements.Count == 0)
            return false;

        return block.Statements[^1] switch
        {
            ReturnStatement or RejectStatement => true,
            IfStatement { ElseBlock: { } elseBlock } ifs => Diverges(ifs.ThenBlock) && Diverges(elseBlock),
            _ => false,
        };
    }

    private static IReadOnlyList<AstNode> FactsEntering(
        AstNode parent, AstNode child, IReadOnlyList<AstNode> facts)
    {
        switch (parent)
        {
            case MatchExpr match:
            {
                foreach (var arm in match.Arms)
                {
                    var isGuard = ReferenceEquals(child, arm.Guard);
                    if (!isGuard && !ReferenceEquals(child, arm.Body)) continue;

                    var inside = DropShadowed(facts, HirReader.ArmBoundNames(match, arm));
                    return isGuard || arm.Guard is null
                        ? inside
                        : Concat(inside, FactsOf(arm.Guard));
                }
                return facts; // the subject, evaluated outside every arm
            }
            case TableExpr table:
            {
                foreach (var row in table.Rows)
                {
                    if (!ReferenceEquals(child, row.Result)) continue;
                    var bound = new List<string>();
                    foreach (var pattern in row.Patterns)
                        bound.AddRange(HirReader.ArmBoundNames(pattern));
                    return DropShadowed(facts, bound);
                }
                return facts; // an input column
            }
            case LambdaExpr lambda when ReferenceEquals(child, lambda.Body):
                return DropShadowed(facts, new[] { lambda.Parameter });

            case BinaryExpr conjunction when IsConjunction(conjunction.Operator)
                && ReferenceEquals(child, conjunction.Right):
                return Concat(facts, FactsOf(conjunction.Left));
            case BinaryExpr disjunction when IsDisjunction(disjunction.Operator)
                && ReferenceEquals(child, disjunction.Right):
                return Concat(facts, FactsOfNegated(disjunction.Left));
            default:
                return facts;
        }
    }

    private static IReadOnlyList<AstNode> DropShadowed(
        IReadOnlyList<AstNode> facts, IEnumerable<string> bound)
    {
        var names = new List<string>(bound);
        if (names.Count == 0 || facts.Count == 0) return facts;
        var kept = new List<AstNode>(facts.Count);
        foreach (var fact in facts)
        {
            var shadowed = false;
            foreach (var name in names)
                if (FreeIdentifiers.ReferencesName(fact, name)) { shadowed = true; break; }
            if (!shadowed) kept.Add(fact);
        }
        return kept;
    }

    internal static IReadOnlyList<AstNode> Concat(IReadOnlyList<AstNode> a, IReadOnlyList<AstNode> b)
    {
        if (b.Count == 0) return a;
        var list = new List<AstNode>(a);
        list.AddRange(b);
        return list;
    }
}
