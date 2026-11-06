using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Ast;

/// <summary>
/// The inverse of every desugaring that gives a comparison a left operand the
/// author never wrote (#289, ADR-0012).
/// <para>
/// Two parser productions synthesize one. <c>ParseComparisonPattern</c> reads
/// <c>&gt;= 100.00</c> in a <c>match</c> arm or <c>table</c> row and builds a
/// <see cref="BinaryExpr"/> over a synthetic <c>_</c>.
/// <c>ParseOneFieldComparison</c> reads <c>Total: &gt; 30.00 &amp;&amp; &lt; 100.00</c>
/// in an <c>is { … }</c> expectation and builds one comparison for each
/// conjunct over the bound field path.
/// </para>
/// <para>
/// A printer that writes either form back must ask here. The answers carry the
/// operand, so a printer cannot reach the leading form without the operand this
/// class gives it, and cannot drop a term the desugaring did not add.
/// </para>
/// </summary>
public static class ComparisonPatterns
{
    /// <summary>The relational operators a leading-operator pattern may use.</summary>
    public static bool IsRelationalOperator(string op) =>
        op is "<" or "<=" or ">" or ">=";

    /// <summary>
    /// The operators a colon-bound field expectation may use. The parser reads
    /// them with <c>IsPatternComparisonOp</c>, which adds equality to the
    /// relational four.
    /// </summary>
    public static bool IsFieldComparisonOperator(string op) =>
        IsRelationalOperator(op) || op is "==" or "!=";

    /// <summary>
    /// The operators that join a field expectation's comparisons into a
    /// chain, <c>Total: &gt; 1 || &lt; 3</c>. The parser reads them with
    /// <c>ParseFieldExpectationChain</c>; every reader of a chain asks here.
    /// </summary>
    public static bool IsChainOperator(string op) =>
        op is "&&" or "||";

    /// <summary>The two parts a printer writes for a comparison in its
    /// leading-operator form: the operator, then the operand.</summary>
    public readonly record struct LeadingComparison(string Operator, AstNode Operand);

    /// <summary>
    /// One entry of a colon-bound field expectation. <see cref="Comparison"/>
    /// holds the leading form when the bound field factors out of the entry.
    /// A null <see cref="Comparison"/> means the author wrote
    /// <see cref="Whole"/> as an ordinary expression, and the printer must
    /// write all of it.
    /// </summary>
    public readonly record struct FieldExpectationEntry(
        string Connector,
        LeadingComparison? Comparison,
        AstNode Whole);

    /// <summary>True when <paramref name="pattern"/> is a leading-operator
    /// comparison pattern: a binary whose left operand is the synthetic <c>_</c>
    /// placeholder and whose operator is relational.</summary>
    public static bool IsLeadingOperatorPattern(AstNode pattern) =>
        AsLeadingOperatorPattern(pattern) is not null;

    /// <summary>
    /// The leading form of a comparison pattern, or null when
    /// <paramref name="pattern"/> is not one. Only the four relational
    /// operators over the synthetic <c>_</c> count, so a user-authored
    /// <c>_ + 1</c> or <c>_ == 1</c> keeps both operands.
    /// </summary>
    public static LeadingComparison? AsLeadingOperatorPattern(AstNode pattern) =>
        pattern is BinaryExpr { Left: IdentifierExpr { Name: "_" } } b && IsRelationalOperator(b.Operator)
            ? new LeadingComparison(b.Operator, b.Right)
            : null;

    /// <summary>
    /// The leading form of one colon-bound comparison over
    /// <paramref name="path"/>, or null when <paramref name="predicate"/> is
    /// not one. The left operand must spell the bound path exactly as
    /// <c>FieldPathExpr</c> builds it, and the operator must be one the parser
    /// accepts after the colon.
    /// </summary>
    public static LeadingComparison? AsFieldComparison(AstNode predicate, IReadOnlyList<string> path) =>
        predicate is BinaryExpr b && IsFieldComparisonOperator(b.Operator) && SpellsPath(b.Left, path)
            ? new LeadingComparison(b.Operator, b.Right)
            : null;

    /// <summary>
    /// The entries a colon-bound field expectation factors into, in source
    /// order, or null when <paramref name="predicate"/> is not a chain
    /// <c>ParseFieldExpectationChain</c> builds over <paramref name="path"/>.
    /// <para>
    /// That production folds to the LEFT, and it reads a conjunct that does not
    /// open with a comparison operator through <c>ParseExpr</c>, which consumes
    /// the rest of the chain. Only the last entry may therefore keep both
    /// operands. An answer with an unfactored entry anywhere else would print
    /// text the same production reads back as a different tree.
    /// </para>
    /// </summary>
    public static IReadOnlyList<FieldExpectationEntry>? FieldExpectationEntries(
        AstNode predicate, IReadOnlyList<string> path)
    {
        var entries = new List<FieldExpectationEntry>();
        if (!Collect(predicate, path, entries))
            return null;

        entries.Reverse();

        // Only the LAST entry may keep both operands. NO SOURCE reaches this
        // guard: the fold goes left only for a conjunct that OPENS with a
        // comparison operator, and such a conjunct always factors, while the
        // first conjunct that does not open with one is read by ParseExpr, which
        // swallows the rest of the chain and so can only ever be last. It stays
        // because this is a PUBLIC entry point, and a caller that hands over a
        // tree the parser cannot spell must be declined rather than answered
        // with a chain that reads back differently. Both halves of that claim
        // are pinned in ComparisonPatternsTests.
        return entries.Take(entries.Count - 1).All(e => e.Comparison is not null) ? entries : null;
    }

    private static bool Collect(AstNode node, IReadOnlyList<string> path, List<FieldExpectationEntry> entries)
    {
        if (node is BinaryExpr chain && IsChainOperator(chain.Operator))
        {
            entries.Add(new FieldExpectationEntry(
                chain.Operator, AsFieldComparison(chain.Right, path), chain.Right));
            return Collect(chain.Left, path, entries);
        }

        if (AsFieldComparison(node, path) is not { } head)
            return false;

        entries.Add(new FieldExpectationEntry(string.Empty, head, node));
        return true;
    }

    /// <summary>
    /// One entry of a nested structural expectation: the path segments below
    /// the block's own, and the expectation bound to them.
    /// </summary>
    public sealed record NestedEntry(IReadOnlyList<string> Path, IReadOnlyList<FieldExpectationEntry> Expectation);

    /// <summary>The block a nested structural expectation factors into: the
    /// path the block binds, and its entries.</summary>
    public sealed record NestedExpectation(IReadOnlyList<string> Path, IReadOnlyList<NestedEntry> Entries);

    /// <summary>
    /// The block a nested structural expectation (<c>Line: { Qty: 2, Price: &gt; 0.00 }</c>)
    /// factors into, or null when <paramref name="predicate"/> is not one.
    /// <para>
    /// <c>ParseNestedFieldExpectation</c> prefixes every entry with the block's
    /// path and folds them with <c>&amp;&amp;</c> to the LEFT, keeping nothing
    /// that says where the block was. The path is therefore read back as the
    /// longest prefix EVERY entry shares. Reading it off the first entry alone
    /// would be wrong: <c>ParseNestedEntry</c> reads an entry name with
    /// <c>ParseDottedNamePath</c>, so <c>Line: { Sub.Qty: 1, Other: 2 }</c>
    /// gives a first entry that reaches deeper than the block does.
    /// </para>
    /// <para>
    /// The fold is ambiguous — two entries on one field and one chain of two
    /// comparisons build the same tree — so this answers a spelling of the
    /// tree, not the author's own.
    /// </para>
    /// </summary>
    public static NestedExpectation? AsNestedExpectation(AstNode predicate)
    {
        if (BoundPathOf(predicate) is not { Count: > 1 } first)
            return null;

        // An entry may carry a sub-path of its own, so the first entry's path
        // says nothing about where the block ends. Split on the SHORTEST path
        // the block can bind, which is the finest split the fold allows, and
        // read the block's own path off every entry the split found.
        var probe = first.Take(1).ToList();

        var conjuncts = new List<AstNode>();
        Flatten(predicate, probe, conjuncts);

        var found = new List<(IReadOnlyList<string> Path, IReadOnlyList<FieldExpectationEntry> Expectation)>();
        foreach (var conjunct in conjuncts)
        {
            if (BoundPathOf(conjunct) is not { } path
                || !StartsWith(path, probe)
                || path.Count == probe.Count)
            {
                return null;
            }
            if (FieldExpectationEntries(conjunct, path) is not { } expectation)
                return null;
            found.Add((path, expectation));
        }

        if (found.Count == 0)
            return null;

        // Every entry keeps at least one segment of its own, so the block stops
        // one segment short of the shortest entry.
        var block = CommonPrefix(found.Select(e => e.Path).ToList(), found.Min(e => e.Path.Count) - 1);
        if (block.Count == 0)
            return null;

        return new NestedExpectation(
            block,
            found.Select(e => new NestedEntry(e.Path.Skip(block.Count).ToList(), e.Expectation)).ToList());
    }

    private static List<string> CommonPrefix(List<IReadOnlyList<string>> paths, int longest)
    {
        var prefix = new List<string>();
        for (var i = 0; i < longest; i++)
        {
            var segment = paths[0][i];
            if (paths.Any(p => !string.Equals(p[i], segment, System.StringComparison.Ordinal)))
                break;
            prefix.Add(segment);
        }
        return prefix;
    }

    /// <summary>
    /// The entries of a LEFT-folded <c>&amp;&amp;</c> spine. The block fold and
    /// an entry's own chain use the same operator, so a right operand starts a
    /// new entry only when it roots UNDER the block's path. Everything else is
    /// a chain tail, and the node that holds it stays whole — re-folding the
    /// author's own parentheses to the left would move the program.
    /// </summary>
    private static void Flatten(AstNode node, IReadOnlyList<string> block, List<AstNode> conjuncts)
    {
        if (node is BinaryExpr { Operator: "&&" } chain
            && BoundPathOf(chain.Right) is { } path
            && StartsWith(path, block)
            && path.Count > block.Count)
        {
            Flatten(chain.Left, block, conjuncts);
            conjuncts.Add(chain.Right);
            return;
        }
        conjuncts.Add(node);
    }

    private static bool StartsWith(IReadOnlyList<string> path, IReadOnlyList<string> prefix) =>
        path.Count >= prefix.Count
        && !prefix.Where((segment, i) => !string.Equals(path[i], segment, System.StringComparison.Ordinal)).Any();

    /// <summary>The field path a conjunct's own chain roots at: the leftmost
    /// comparison's left operand, which every entry of that chain shares.</summary>
    private static IReadOnlyList<string>? BoundPathOf(AstNode conjunct)
    {
        var node = conjunct;
        while (node is BinaryExpr chain && IsChainOperator(chain.Operator))
            node = chain.Left;

        return node is BinaryExpr b && IsFieldComparisonOperator(b.Operator)
            ? PathOf(b.Left)
            : null;
    }

    private static IReadOnlyList<string>? PathOf(AstNode node) => node switch
    {
        IdentifierExpr id => new[] { id.Name },
        QualifiedIdentifierExpr q => q.Parts,
        _ => null,
    };

    private static bool SpellsPath(AstNode left, IReadOnlyList<string> path) => left switch
    {
        IdentifierExpr id => path.Count == 1 && string.Equals(id.Name, path[0], System.StringComparison.Ordinal),
        QualifiedIdentifierExpr q => q.Parts.SequenceEqual(path, System.StringComparer.Ordinal),
        _ => false,
    };
}
