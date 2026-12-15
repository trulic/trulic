using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Formatting;

/// <summary>A field expectation in an <c>is { … }</c> pattern. The formatter reads a chain of comparisons
/// rooted at a field, <c>Total: &gt; 1 &amp;&amp; &lt; 9</c>, and a nested block, <c>Line: { Qty: 2 }</c>,
/// as one conjunction of comparisons on full field paths, and writes that conjunction back in its shortest
/// nested form.</summary>
internal sealed partial class TreeDocBuilder
{
    private abstract class Predicate
    {
        public SyntaxNode? Node { get; init; }
    }

    private sealed class Comparison(IReadOnlyList<string> path, string op, SyntaxNode operand) : Predicate
    {
        public IReadOnlyList<string> Path { get; } = path;
        public string Op { get; } = op;
        public SyntaxNode Operand { get; } = operand;
    }

    private sealed class Chain(Predicate left, string op, Predicate right) : Predicate
    {
        public Predicate Left { get; } = left;
        public string Op { get; } = op;
        public Predicate Right { get; } = right;
    }

    private sealed class Other : Predicate;

    private readonly record struct Entry(string Connector, Comparison? Comparison, Predicate Whole);

    private sealed record NestedEntry(IReadOnlyList<string> Path, IReadOnlyList<Entry> Expectation);

    private static bool IsFieldComparisonOperator(string op) => IsRelationalOperator(op) || op is "==" or "!=";

    private Doc BuildPatternItem(SyntaxNode item)
    {
        if (IsRedacted(item))
            return T(DocRedaction.Placeholder);
        var expectation = item.ChildNodes().Last();
        if (item.ChildNode(SyntaxKind.FieldPath) is not { } written)
            return Expr(expectation);

        var path = PathParts(written);
        if (IsComparisonChain(expectation))
        {
            if (IsRedacted(expectation) || IsRedacted(Unwrap(expectation)))
                return T(DocRedaction.Placeholder);
            return FieldExpectationEntries(ChainPredicate(expectation, path), path) is { } entries
                ? Doc.Concat(T(string.Join(".", path) + ": "), FieldRelative(entries))
                : Expr(expectation);
        }

        if (expectation.Kind == SyntaxKind.NestedFieldExpectation)
        {
            if (IsRedacted(expectation) || IsRedacted(Unwrap(expectation)))
                return T(DocRedaction.Placeholder);
            return AsNestedExpectation(NestedPredicate(expectation, path)) is { } nested
                ? Doc.Concat(T(string.Join(".", nested.Path) + ": "),
                    BraceFields(nested.Entries.Select(BuildNestedEntry).ToList(), IsWrittenMultiline(expectation)))
                : Expr(expectation);
        }

        return Doc.Concat(T(string.Join(".", path) + ": "), Expr(expectation));
    }

    private static List<string> PathParts(SyntaxNode path) =>
        path.ChildTokens().Where(t => t.Kind != TokenKind.Dot).Select(t => t.Value).ToList();

    private static bool IsComparisonChain(SyntaxNode node)
    {
        while (node.Kind == SyntaxKind.BinaryPattern)
            node = node.ChildNodes().First();
        return node.Kind == SyntaxKind.FieldComparisonExpectation;
    }

    private static Predicate ChainPredicate(SyntaxNode node, IReadOnlyList<string> path)
    {
        if (node.Kind == SyntaxKind.FieldComparisonExpectation)
        {
            var (_, op, operand) = BinaryParts(node);
            return new Comparison(path, op, operand);
        }
        if (node.Kind == SyntaxKind.BinaryPattern && IsComparisonChain(node))
        {
            var (left, op, right) = BinaryParts(node);
            return new Chain(ChainPredicate(left!, path), op, right.Kind == SyntaxKind.FieldComparisonExpectation
                ? ChainPredicate(right, path)
                : ExpressionPredicate(right)) { Node = node };
        }
        return ExpressionPredicate(node);
    }

    private static Predicate NestedPredicate(SyntaxNode nested, IReadOnlyList<string> parent)
    {
        Predicate? conjunction = null;
        foreach (var entry in nested.ChildNodes(SyntaxKind.FieldExpectation))
        {
            var path = parent.Concat(PathParts(entry.ChildNode(SyntaxKind.FieldPath)!)).ToList();
            var expectation = entry.ChildNodes().Last();
            Predicate predicate = IsComparisonChain(expectation) ? ChainPredicate(expectation, path)
                : expectation.Kind == SyntaxKind.NestedFieldExpectation ? NestedPredicate(expectation, path)
                : new Comparison(path, "==", expectation);
            conjunction = conjunction is null ? predicate : new Chain(conjunction, "&&", predicate);
        }
        return conjunction ?? new Other { Node = nested };
    }

    // An expression read as a predicate: `&&` and `||` chain, and a comparison whose left side is a field
    // name compares that field.
    private static Predicate ExpressionPredicate(SyntaxNode node)
    {
        node = Unwrap(node);
        if (node.Kind is SyntaxKind.BinaryExpression or SyntaxKind.BinaryPattern or SyntaxKind.ComparisonPattern)
        {
            var (left, op, right) = BinaryParts(node);
            if (left is not null && op is "&&" or "||")
                return new Chain(ExpressionPredicate(left), op, ExpressionPredicate(right)) { Node = node };
            if (IsFieldComparisonOperator(op) && (left is null ? ["_"] : PathOf(left)) is { } path)
                return new Comparison(path, op, right) { Node = node };
        }
        return new Other { Node = node };
    }

    private static List<string>? PathOf(SyntaxNode node)
    {
        node = Unwrap(node);
        return node.Kind is SyntaxKind.NameExpression or SyntaxKind.QualifiedNameExpression
            ? node.ChildTokens().Where(t => t.Kind is not (TokenKind.Dot or TokenKind.Newline)).Select(t => t.Value).ToList()
            : null;
    }

    private static Comparison? AsFieldComparison(Predicate predicate, IReadOnlyList<string> path) =>
        predicate is Comparison c && c.Path.SequenceEqual(path, StringComparer.Ordinal) ? c : null;

    private static List<Entry>? FieldExpectationEntries(Predicate predicate, IReadOnlyList<string> path)
    {
        var entries = new List<Entry>();
        var node = predicate;
        while (node is Chain chain && chain.Op is "&&" or "||")
        {
            entries.Add(new Entry(chain.Op, AsFieldComparison(chain.Right, path), chain.Right));
            node = chain.Left;
        }
        if (AsFieldComparison(node, path) is not { } head)
            return null;
        entries.Add(new Entry(string.Empty, head, node));
        entries.Reverse();
        return entries.Take(entries.Count - 1).All(e => e.Comparison is not null) ? entries : null;
    }

    private static (IReadOnlyList<string> Path, IReadOnlyList<NestedEntry> Entries)? AsNestedExpectation(Predicate predicate)
    {
        if (BoundPathOf(predicate) is not { Count: > 1 } first)
            return null;

        var probe = first.Take(1).ToList();
        var conjuncts = new List<Predicate>();
        Flatten(predicate, probe, conjuncts);

        var found = new List<(IReadOnlyList<string> Path, IReadOnlyList<Entry> Expectation)>();
        foreach (var conjunct in conjuncts)
        {
            if (BoundPathOf(conjunct) is not { } path || !StartsWith(path, probe) || path.Count == probe.Count)
                return null;
            if (FieldExpectationEntries(conjunct, path) is not { } expectation)
                return null;
            found.Add((path, expectation));
        }

        var longest = found.Min(e => e.Path.Count) - 1;
        var block = new List<string>();
        for (var i = 0; i < longest; i++)
        {
            var segment = found[0].Path[i];
            if (found.Any(e => !string.Equals(e.Path[i], segment, StringComparison.Ordinal)))
                break;
            block.Add(segment);
        }
        if (block.Count == 0)
            return null;

        return (block, found.Select(e => new NestedEntry(e.Path.Skip(block.Count).ToList(), e.Expectation)).ToList());
    }

    private static void Flatten(Predicate node, IReadOnlyList<string> block, List<Predicate> conjuncts)
    {
        if (node is Chain { Op: "&&" } chain
            && BoundPathOf(chain.Right) is { } path
            && StartsWith(path, block)
            && path.Count > block.Count)
        {
            Flatten(chain.Left, block, conjuncts);
            if (chain.Right is Chain { Op: "&&" } right && ComparedPaths(right).Select(path => string.Join(".", path)).Distinct(StringComparer.Ordinal).Skip(1).Any())
                Flatten(right, block, conjuncts);
            else
                conjuncts.Add(chain.Right);
            return;
        }
        conjuncts.Add(node);
    }

    private static IEnumerable<IReadOnlyList<string>> ComparedPaths(Predicate predicate) => predicate switch
    {
        Chain chain => ComparedPaths(chain.Left).Concat(ComparedPaths(chain.Right)),
        Comparison comparison => [comparison.Path],
        _ => [],
    };

    private static bool StartsWith(IReadOnlyList<string> path, IReadOnlyList<string> prefix) =>
        path.Count >= prefix.Count
        && !prefix.Where((segment, i) => !string.Equals(path[i], segment, StringComparison.Ordinal)).Any();

    private static IReadOnlyList<string>? BoundPathOf(Predicate conjunct)
    {
        var node = conjunct;
        while (node is Chain chain)
            node = chain.Left;
        return node is Comparison c ? c.Path : null;
    }

    private Doc BuildNestedEntry(NestedEntry entry)
    {
        var name = T(string.Join(".", entry.Path) + ": ");
        if (entry.Expectation is [{ Connector: "", Comparison: { Op: "==" } only }])
            return Doc.Concat(name, Expr(only.Operand));
        return Doc.Concat(name, FieldRelative(entry.Expectation));
    }

    private Doc FieldRelative(IReadOnlyList<Entry> entries)
    {
        var parts = new List<Doc>();
        foreach (var entry in entries)
        {
            if (parts.Count > 0)
                parts.Add(T(" " + entry.Connector + " "));

            parts.Add(entry.Comparison is { } cmp
                ? Doc.Concat(T(cmp.Op + " "), ParenIf(cmp.Operand, Prec(cmp.Operand) < AdditiveLevel))
                : entry.Whole.Node is { } whole ? Expr(whole) : Doc.Nil);
        }
        return Doc.Concat(parts);
    }
}
