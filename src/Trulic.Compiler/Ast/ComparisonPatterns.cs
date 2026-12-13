using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Ast;

public static class ComparisonPatterns
{
    public static bool IsRelationalOperator(string op) =>
        op is "<" or "<=" or ">" or ">=";

    public static bool IsFieldComparisonOperator(string op) =>
        IsRelationalOperator(op) || op is "==" or "!=";

    public static bool IsChainOperator(string op) =>
        op is "&&" or "||";

    public readonly record struct LeadingComparison(string Operator, AstNode Operand);

    public readonly record struct FieldExpectationEntry(
        string Connector,
        LeadingComparison? Comparison,
        AstNode Whole);

    public static bool IsLeadingOperatorPattern(AstNode pattern) =>
        AsLeadingOperatorPattern(pattern) is not null;

    public static LeadingComparison? AsLeadingOperatorPattern(AstNode pattern) =>
        pattern is BinaryExpr { Left: IdentifierExpr { Name: "_" } } b && IsRelationalOperator(b.Operator)
            ? new LeadingComparison(b.Operator, b.Right)
            : null;

    public static LeadingComparison? AsFieldComparison(AstNode predicate, IReadOnlyList<string> path) =>
        predicate is BinaryExpr b && IsFieldComparisonOperator(b.Operator) && SpellsPath(b.Left, path)
            ? new LeadingComparison(b.Operator, b.Right)
            : null;

    public static IReadOnlyList<FieldExpectationEntry>? FieldExpectationEntries(
        AstNode predicate, IReadOnlyList<string> path)
    {
        var entries = new List<FieldExpectationEntry>();
        if (!Collect(predicate, path, entries))
            return null;

        entries.Reverse();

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

    public sealed record NestedEntry(IReadOnlyList<string> Path, IReadOnlyList<FieldExpectationEntry> Expectation);

    public sealed record NestedExpectation(IReadOnlyList<string> Path, IReadOnlyList<NestedEntry> Entries);

    public static NestedExpectation? AsNestedExpectation(AstNode predicate)
    {
        if (BoundPathOf(predicate) is not { Count: > 1 } first)
            return null;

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
