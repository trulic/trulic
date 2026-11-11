using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The facts a guard establishes at each evaluated node of an expression root,
/// read by every rule that a guard can satisfy: a divisor
/// (<see cref="DivisionGuardAnalyzer"/>) and an <c>Option</c> read as its
/// payload (<see cref="OptionPresence"/>, #1360). A fact is a comparison
/// known true there. Entry preconditions hold throughout the root, an
/// <c>if</c> condition holds in its then-branch (its negation in the
/// else-branch), a diverging guard (<c>if C { return/reject }</c>) makes
/// <c>!C</c> hold for the statements that follow it, and a short-circuit
/// operator's left operand holds entering its right one (<c>C</c> for
/// <c>&amp;&amp;</c>, <c>!C</c> for <c>||</c>). A binder that rebinds a name
/// drops every fact about the old binding.
/// </summary>
internal static class GuardFlow
{
    /// <summary>What a rule does at each node the walk reaches, with the facts
    /// that hold there.</summary>
    internal abstract class Visitor
    {
        /// <summary>An evaluated node, after its children.</summary>
        public abstract void Node(AstNode node, IReadOnlyList<AstNode> facts);

        /// <summary>A node inside a match-arm or table-row pattern.</summary>
        public virtual void Pattern(AstNode node, IReadOnlyList<AstNode> facts) { }

        /// <summary>The facts a <c>let</c> states about its name, from the
        /// facts that held at its value.</summary>
        public virtual IEnumerable<AstNode> Bound(LetStatement let, IReadOnlyList<AstNode> facts) => [];
    }

    /// <summary>Walks <paramref name="root"/> with <paramref name="entryFacts"/>
    /// holding at its start.</summary>
    internal static void Walk(AstNode root, IReadOnlyList<AstNode> entryFacts, Visitor visitor)
    {
        if (root is Block block)
            WalkBlock(block, entryFacts, visitor);
        else
            WalkExpr(root, entryFacts, visitor);
    }

    /// <summary>The facts the entry guards of <paramref name="expressionRoot"/>
    /// state: the checks that ran before it, or their negation where the root
    /// runs after one failed.</summary>
    internal static IReadOnlyList<AstNode> EntryGuards(
        ExpressionRoot expressionRoot, IReadOnlyList<CodeRoot> codeRoots)
    {
        foreach (var root in codeRoots)
        {
            if (!ReferenceEquals(root.Node, expressionRoot.Node)) continue;
            var facts = new List<AstNode>();
            foreach (var guard in root.InitialGuards)
            {
                var node = !expressionRoot.Scope.ContainsKey("self")
                    && FreeIdentifiers.ReferencesName(guard.Node, "self")
                        ? SelfFieldNormalizer.Normalize(guard.Node)
                        : guard.Node;
                facts.AddRange(guard.Negated ? FactsOfNegated(node) : FactsOf(node));
            }
            return facts;
        }
        return System.Array.Empty<AstNode>();
    }

    internal static void WalkBlock(
        Block block, IReadOnlyList<AstNode> facts, Visitor visitor)
    {
        // `facts` accumulates as diverging guards narrow the remaining statements.
        var current = new List<AstNode>(facts);
        foreach (var stmt in block.Statements)
        {
            // A form the statement walk does not know still has its divisions
            // checked — it loses the narrowing, never a division. Discarding
            // this answer is what made the claim false: a statement kind
            // dropped from the switch took its divisions with it.
            if (!WalkStatement(stmt, current, visitor))
                foreach (var child in AstWalk.EvaluatedChildren(stmt))
                    WalkExpr(child, current, visitor);

            // An early-return guard establishes its negation for everything after
            // it: once `if d == 0 { reject }` has run, the rest of the block only
            // executes when `d != 0`.
            if (stmt is IfStatement { ElseBlock: null } guard && Diverges(guard.ThenBlock))
                current.AddRange(FactsOfNegated(guard.Condition));

            // A `let` that rebinds a name drops every fact naming it: the
            // fact's `b` and a later `b` are different bindings.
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

    /// <summary>
    /// Walk one statement, and report whether this is a form that carries
    /// facts. FALSE rather than a silent skip: a statement kind added to the
    /// language reaches the generic child descent instead of vanishing, which
    /// costs the narrowing but never a division.
    /// </summary>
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

    internal static void WalkExpr(
        AstNode node, IReadOnlyList<AstNode> facts, Visitor visitor)
    {
        switch (node)
        {
            case IfExpr ife:
                WalkExpr(ife.Condition, facts, visitor);
                WalkExpr(ife.ThenBranch, Concat(facts, FactsOf(ife.Condition)), visitor);
                WalkExpr(ife.ElseBranch, Concat(facts, FactsOfNegated(ife.Condition)), visitor);
                break;
            // A match arm's body and a table row's result are STATEMENTS, and
            // they reach this walk as evaluated children. Route them back to
            // the statement walk: the facts a guard establishes — an early
            // return, an if/else branch — live there and nowhere else, so
            // descending them as plain expressions loses every guard written
            // inside an arm and demands one the author has already written.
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

    /// <summary>
    /// A node written inside a match-arm or table-row PATTERN, with the facts
    /// that hold at the pattern. The binder walk does not enter a pattern, so
    /// a visitor resolves names there against the root scope.
    /// </summary>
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

    /// <summary>
    /// The boolean spine's operator vocabulary, read from one place. Three
    /// sites in this file branch on it — <see cref="FactsOf"/>,
    /// <see cref="FactsOfNegated"/> and <see cref="FactsEntering"/> — and a
    /// site that learns a spelling the others do not stops honouring a guard
    /// in silence, which is the defect this rule keeps re-acquiring.
    /// <para>
    /// The keyword spellings are the ones the rest of the toolchain already
    /// reads for the same operators: <c>CommonEmitter.MapOperator</c> lowers
    /// <c>and</c> to <c>&amp;&amp;</c>, and <c>MutationVariantGenerator</c>
    /// and <c>UfcsRewriter</c> take both spellings. No parser rule builds them
    /// today, so <c>DivisionGuardAnalyzerTests</c> pins them at the AST.
    /// </para>
    /// </summary>
    internal static bool IsConjunction(string op) => op is "&&" or "and";

    /// <inheritdoc cref="IsConjunction"/>
    internal static bool IsDisjunction(string op) => op is "||" or "or";

    /// <summary>The atomic conditions known true when <paramref name="cond"/> holds.</summary>
    internal static IReadOnlyList<AstNode> FactsOf(AstNode cond) => cond switch
    {
        BinaryExpr bin when IsConjunction(bin.Operator) =>
            FactsOf(bin.Left).Concat(FactsOf(bin.Right)).ToList(),
        UnaryExpr { Operator: "!" } not => FactsOfNegated(not.Operand),
        // A disjunction asserts neither side on its own.
        BinaryExpr bin when IsDisjunction(bin.Operator) => System.Array.Empty<AstNode>(),
        _ => new[] { cond },
    };

    /// <summary>The atomic conditions known true when <paramref name="cond"/> is false.</summary>
    internal static IReadOnlyList<AstNode> FactsOfNegated(AstNode cond) => cond switch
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

    // -------------------------------------------------------------------------
    // Control flow
    // -------------------------------------------------------------------------

    /// <summary>True when the block cannot fall through — it always returns or rejects.</summary>
    internal static bool Diverges(Block block)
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


    // -------------------------------------------------------------------------
    // Structural equality (location-insensitive) and AST traversal
    // -------------------------------------------------------------------------

    /// <summary>
    /// Location-insensitive structural equality for the divisor shapes a guard
    /// can name: identifiers, literals, member access, indexing, unary/binary
    /// arithmetic, and calls. An unrecognised pairing is conservatively treated
    /// as "not provably equal".
    /// </summary>
    internal static bool SameExpr(AstNode? a, AstNode? b)
    {
        if (a is null || b is null || a.GetType() != b.GetType()) return false;

        return (a, b) switch
        {
            (IdentifierExpr x, IdentifierExpr y) => x.Name == y.Name,
            (LiteralExpr x, LiteralExpr y) => x.Kind == y.Kind && x.RawValue == y.RawValue,
            (MemberAccessExpr x, MemberAccessExpr y) => x.MemberName == y.MemberName && SameExpr(x.Object, y.Object),
            (IndexExpr x, IndexExpr y) => SameExpr(x.Collection, y.Collection) && SameExpr(x.Index, y.Index),
            (UnaryExpr x, UnaryExpr y) => x.Operator == y.Operator && SameExpr(x.Operand, y.Operand),
            (BinaryExpr x, BinaryExpr y) => x.Operator == y.Operator && SameExpr(x.Left, y.Left) && SameExpr(x.Right, y.Right),
            (CallExpr x, CallExpr y) => SameExpr(x.Target, y.Target) && SameArgs(x.Arguments, y.Arguments),
            _ => false,
        };
    }

    private static bool SameArgs(IReadOnlyList<AstNode> a, IReadOnlyList<AstNode> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!SameExpr(a[i], b[i])) return false;
        return true;
    }

    /// <summary>
    /// What holds INSIDE one evaluated child. A binder rebinds its name for
    /// its body, so a fact about the OUTER name is not a fact about this one —
    /// the same rule <c>BoundSites.DropShadowed</c> applies to a path guard. A
    /// fact written inside the body is established after the rebind and
    /// survives. An arm's <c>when</c> clause holds in that arm's body, which is
    /// the only place it can be read.
    /// <para>
    /// REACHING the children stays <see cref="AstWalk.EvaluatedChildren"/>'s
    /// job; this says only what is true once you are there. That split is the
    /// point: a new evaluated edge is descended whether or not this knows how
    /// to narrow it, where a hand-written child set here would drop it. Every
    /// round of this rule's history is one place a private copy of a walk was
    /// weaker than the walk it copied.
    /// </para>
    /// </summary>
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

                    var inside = DropShadowed(facts, ExpressionTypes.ArmBoundNames(match, arm));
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
                        bound.AddRange(ExpressionTypes.ArmBoundNames(pattern));
                    return DropShadowed(facts, bound);
                }
                return facts; // an input column
            }
            case LambdaExpr lambda when ReferenceEquals(child, lambda.Body):
                return DropShadowed(facts, new[] { lambda.Parameter });

            // The cases above are SCOPE: a binder rebinds a name, so facts
            // about the old binding are dropped. The cases below are CONTROL
            // FLOW: the host reaches this child only under a condition, so
            // facts are added. The two read alike and mean opposite things, so
            // a new case belongs in whichever group its question falls in.

            // The host short-circuits both operators, so the LEFT operand is a
            // guard for the right one: a conjunction runs the right operand
            // only when the left one is true, a disjunction only when it is
            // false. The fact holds entering the RIGHT child and nowhere else —
            // a guard written after the division proves nothing, because the
            // division already ran.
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

    /// <summary>
    /// The facts that survive rebinding <paramref name="bound"/>. A fact whose
    /// text names a rebound identifier is about the OLD binding and proves
    /// nothing about the new one — matching facts to divisors by name without
    /// this lets a `check b != 0` on a parameter satisfy the guard for a
    /// shadowing arm binder, and the division throws at runtime.
    /// </summary>
    internal static IReadOnlyList<AstNode> DropShadowed(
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
