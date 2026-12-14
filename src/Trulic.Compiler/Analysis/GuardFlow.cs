using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class GuardFlow
{
    internal abstract class Visitor
    {
        public virtual void Enter(BoundNode node, IReadOnlyList<BoundExpr> facts) { }

        public virtual void Node(BoundNode node, IReadOnlyList<BoundExpr> facts) { }

        public virtual void Leave(BoundNode node) { }

        public virtual IEnumerable<BoundExpr> Bound(BoundLet let, IReadOnlyList<BoundExpr> facts) => [];
    }

    internal static void Walk(BoundNode root, IReadOnlyList<BoundExpr> entryFacts, Visitor visitor) =>
        WalkNode(root, entryFacts, visitor);

    private static void WalkBlock(
        BoundBlock block, IReadOnlyList<BoundExpr> facts, Visitor visitor)
    {
        // `facts` accumulates as diverging guards narrow the remaining statements.
        var current = new List<BoundExpr>(facts);
        foreach (var stmt in block.Statements)
        {
            WalkNode(stmt, current, visitor);

            if (stmt is BoundIf { Else: null } guard && Diverges(guard.Then))
                current.AddRange(FactsOfNegated(guard.Condition));

            if (stmt is BoundLet let)
            {
                var bound = visitor.Bound(let, current).ToList();
                current = new List<BoundExpr>(DropShadowed(current, [let.Name]));
                current.AddRange(bound);
            }
        }

        if (block.Result is { } result)
            WalkNode(result, current, visitor);
    }

    private static void WalkNode(
        BoundNode node, IReadOnlyList<BoundExpr> facts, Visitor visitor)
    {
        switch (node)
        {
            case BoundConversion conv:
                WalkNode(conv.Operand, facts, visitor);
                return;
            case BoundLanding landing:
                WalkNode(landing.Operand, facts, visitor);
                return;
            case BoundPresentRead present:
                WalkNode(present.Operand, facts, visitor);
                return;
        }

        visitor.Enter(node, facts);

        switch (node)
        {
            case BoundBlock block:
                WalkBlock(block, facts, visitor);
                break;
            case BoundConditional ife:
                WalkNode(ife.Condition, facts, visitor);
                WalkNode(ife.Then, Concat(facts, FactsOf(ife.Condition)), visitor);
                WalkNode(ife.Else, Concat(facts, FactsOfNegated(ife.Condition)), visitor);
                break;
            case BoundIf ifs:
                WalkNode(ifs.Condition, facts, visitor);
                WalkNode(ifs.Then, Concat(facts, FactsOf(ifs.Condition)), visitor);
                if (ifs.Else is { } elseBlock)
                    WalkNode(elseBlock, Concat(facts, FactsOfNegated(ifs.Condition)), visitor);
                break;
            case BoundMatch match:
                WalkNode(match.Subject, facts, visitor);
                foreach (var arm in match.Arms)
                {
                    var inside = DropShadowed(facts, PatternBoundNames(arm.Pattern));
                    if (arm.Guard is { } guard)
                    {
                        WalkNode(guard, inside, visitor);
                        WalkNode(arm.Body, Concat(inside, FactsOf(guard)), visitor);
                    }
                    else
                    {
                        WalkNode(arm.Body, inside, visitor);
                    }
                }
                break;
            case BoundTable table:
                foreach (var input in table.Inputs)
                    WalkNode(input, facts, visitor);
                foreach (var row in table.Rows)
                {
                    var bound = row.Patterns.SelectMany(PatternBoundNames);
                    WalkNode(row.Result, DropShadowed(facts, bound), visitor);
                }
                break;
            case BoundLambda lambda:
                WalkNode(lambda.Body, DropShadowed(facts, [lambda.Parameter]), visitor);
                break;
            case BoundBinary { Operator: "&&" } conj:
                WalkNode(conj.Left, facts, visitor);
                WalkNode(conj.Right, Concat(facts, FactsOf(conj.Left)), visitor);
                break;
            case BoundBinary { Operator: "||" } disj:
                WalkNode(disj.Left, facts, visitor);
                WalkNode(disj.Right, Concat(facts, FactsOfNegated(disj.Left)), visitor);
                break;
            case BoundLet let:
                WalkNode(let.Value, facts, visitor);
                break;
            case BoundReturn ret:
                WalkNode(ret.Value, facts, visitor);
                break;
            case BoundReject rej:
                WalkNode(rej.Error, facts, visitor);
                break;
            case BoundEmit emit:
                WalkNode(emit.Event, facts, visitor);
                break;
            case BoundExpressionStatement es:
                WalkNode(es.Expression, facts, visitor);
                break;
            case BoundReference { SelfObject: { } selfObject }:
                WalkNode(selfObject, facts, visitor);
                break;
            default:
                foreach (var child in HirWalk.EvaluatedChildren(node))
                    WalkNode(child, facts, visitor);
                break;
        }

        visitor.Node(node, facts);
        visitor.Leave(node);
    }

    internal static IReadOnlyList<BoundExpr> FactsOf(BoundExpr cond) => HirBinder.Unwrap(cond) switch
    {
        BoundBinary { Operator: "&&" } bin => FactsOf(bin.Left).Concat(FactsOf(bin.Right)).ToList(),
        BoundUnary { Operator: "!" } not => FactsOfNegated(not.Operand),
        // A disjunction asserts neither side on its own.
        BoundBinary { Operator: "||" } => [],
        var unwrapped => [unwrapped],
    };

    internal static IReadOnlyList<BoundExpr> FactsOfNegated(BoundExpr cond) => HirBinder.Unwrap(cond) switch
    {
        BoundBinary cmp when Flip(cmp.Operator) is { } flipped => [cmp with { Operator = flipped }],
        BoundUnary { Operator: "!" } not => FactsOf(not.Operand),
        // !(a || b) ≡ !a && !b — both negations hold.
        BoundBinary { Operator: "||" } bin => FactsOfNegated(bin.Left).Concat(FactsOfNegated(bin.Right)).ToList(),
        // !(a && b) ≡ !a || !b — a disjunction, nothing asserted.
        _ => [],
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

    private static bool Diverges(BoundBlock block)
    {
        if (block.Result is not null || block.Statements.Length == 0)
            return false;

        return block.Statements[^1] switch
        {
            BoundReturn or BoundReject => true,
            BoundIf { Else: { } elseBlock } ifs => Diverges(ifs.Then) && Diverges(elseBlock),
            _ => false,
        };
    }

    private static IEnumerable<string> PatternBoundNames(BoundPattern pattern)
    {
        switch (pattern)
        {
            case BoundBinderPattern binder:
                yield return binder.Name;
                break;
            case BoundAsPattern @as:
                foreach (var nested in PatternBoundNames(@as.Inner))
                    yield return nested;
                yield return @as.Name;
                break;
            case BoundSomePattern some:
                foreach (var nested in PatternBoundNames(some.Value))
                    yield return nested;
                break;
            case BoundVariantPattern variant:
                foreach (var arg in variant.Payload)
                    foreach (var nested in PatternBoundNames(arg))
                        yield return nested;
                break;
            case BoundRecordPattern record:
                foreach (var field in record.Fields)
                    foreach (var nested in PatternBoundNames(field.Pattern))
                        yield return nested;
                break;
        }
    }

    private static IReadOnlyList<BoundExpr> DropShadowed(
        IReadOnlyList<BoundExpr> facts, IEnumerable<string> bound)
    {
        var names = new List<string>(bound);
        if (names.Count == 0 || facts.Count == 0) return facts;
        var kept = new List<BoundExpr>(facts.Count);
        foreach (var fact in facts)
        {
            var shadowed = false;
            foreach (var name in names)
                if (ReferencesName(fact, name)) { shadowed = true; break; }
            if (!shadowed) kept.Add(fact);
        }
        return kept;
    }

    private static bool ReferencesName(BoundNode node, string name)
    {
        foreach (var current in HirWalk.DescendantsAndSelf(node))
        {
            switch (current)
            {
                case BoundFieldReference { WrittenWithSelf: true }:
                case BoundReference { SelfObject: not null }:
                case BoundReference when current.WrittenPath is ["self", _]:
                    if (string.Equals("self", name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundReference reference:
                    if (string.Equals(reference.Name, name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundPath { Parts.Length: > 0 } path:
                    if (string.Equals(path.Parts[0], name, StringComparison.Ordinal))
                        return true;
                    break;
            }
        }
        return false;
    }

    internal static IReadOnlyList<BoundExpr> Concat(IReadOnlyList<BoundExpr> a, IReadOnlyList<BoundExpr> b)
    {
        if (b.Count == 0) return a;
        var list = new List<BoundExpr>(a);
        list.AddRange(b);
        return list;
    }
}
