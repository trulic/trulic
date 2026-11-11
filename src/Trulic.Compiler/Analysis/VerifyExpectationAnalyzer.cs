using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces ADR-0012's <c>is { … }</c> expectation surface: an assertion about a
/// single field uses the colon binder (<c>Total: &gt; 30.00</c>), and only a
/// whole-subject predicate stays a bare Boolean expression
/// (<c>Items.contains(x)</c>). A colon-less field comparison
/// (<c>Total &gt; 30.00</c>) — a top-level comparison whose left operand is a
/// bare field path — is flagged as
/// <see cref="DiagnosticCodes.ColonlessFieldComparison"/> (TRULIC2068);
/// <see cref="CollectColonlessSites"/> feeds the same locations to
/// <c>compile fix</c>, which inserts the colon.
/// </summary>
public static class VerifyExpectationAnalyzer
{
    /// <summary>A colon-less field comparison: <see cref="Item"/> is the offending
    /// pattern item and <see cref="FieldPath"/> the comparison's left operand,
    /// whose end position is where <c>compile fix</c> inserts the colon.
    /// <see cref="JoinsInto"/> is the item just before it when that item
    /// compares the same field: an <c>is { … }</c> states one condition per
    /// field (#1353), so the fix joins the comparison to that item with
    /// <c>&amp;&amp;</c> instead of adding a second item on the field.</summary>
    public sealed record Site(VerifyPatternItem Item, AstNode FieldPath, VerifyPatternItem? JoinsInto = null);

    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        foreach (var site in CollectColonlessSites(module))
        {
            var path = PathText(site.FieldPath);
            var fixedForm = site.JoinsInto is { Predicate: { } before }
                ? $"join it to the item before it, which compares '{path}' too: "
                  + $"'{path}: {ConditionText(before)} && {ComparisonText(site.Item.Predicate!)}'"
                : $"bind it with a colon: '{path}: {ComparisonText(site.Item.Predicate!)}'";
            yield return new Diagnostic(
                DiagnosticCodes.ColonlessFieldComparison,
                $"Field expectation '{path}' uses a colon-less comparison; {fixedForm}. "
                + "The colon is the single field binder; "
                + "only a whole-subject predicate stays bare (ADR-0012).",
                DiagnosticSeverity.Error,
                site.Item.Location);
        }
        foreach (var diagnostic in OldMemberSpellings(module))
            yield return diagnostic;
    }

    /// <summary>
    /// A member's old spelling in an expectation's field path,
    /// <c>is { Items.length: 2 }</c> (#1249): <see cref="DiagnosticCodes.MemberSpelling"/>
    /// at the segment, as in an expression, so <c>compile fix</c> renames it.
    /// A path reads no call, so a value member's call form cannot occur here.
    /// The parser writes a comparison chain (<c>Items.length: &gt; 2</c>) and
    /// a nested block's entries as comparisons whose path stands at the
    /// comparison, so the path is read here, where it is written: a field or
    /// a chain at the item's start, a nested entry at the entry's start,
    /// after its block's path.
    /// </summary>
    private static IEnumerable<Diagnostic> OldMemberSpellings(ModuleDecl module)
    {
        foreach (var item in PatternItems(module))
        {
            var (path, start, written, spans) = item switch
            {
                { Field: { } field } => (field.Path, field.Location, 0, field.PartSpans),
                { BoundPath: { } chain } => (chain, item.Location, 0, item.BoundPathSpans),
                _ => ((IReadOnlyList<string>?)null, item.Location, 0, (IReadOnlyList<NameSpan>?)null),
            };
            if (path is not null)
            {
                foreach (var diagnostic in OldSpellingsIn(path, start, written, spans))
                    yield return diagnostic;
                continue;
            }
            if (!item.ColonBound || item.Predicate is null)
                continue;
            // A chained entry, `length: > 1 && < 3`, writes its path once, and
            // an outer block's names stand in each of its entries' paths: a
            // name is reported once, where it is written.
            var reported = new HashSet<string>(StringComparer.Ordinal);
            var reportedAt = new HashSet<SourceLocation>();
            foreach (var (entry, at, parent, entrySpans) in NestedEntries(item.Predicate))
            {
                if (entrySpans is null)
                {
                    if (reported.Add(string.Join(".", entry)))
                        foreach (var diagnostic in OldSpellingsIn(entry, at, parent, null))
                            yield return diagnostic;
                    continue;
                }
                foreach (var diagnostic in OldSpellingsIn(entry, at, 0, entrySpans))
                    if (reportedAt.Add(diagnostic.Location))
                        yield return diagnostic;
            }
        }
    }

    /// <summary>The old spellings among <paramref name="path"/>'s segments
    /// from <paramref name="written"/> on, the first of which is written at
    /// <paramref name="start"/>. Where the parser recorded each name's place
    /// (<paramref name="spans"/>), a name is reported there.</summary>
    private static IEnumerable<Diagnostic> OldSpellingsIn(
        IReadOnlyList<string> path, SourceLocation start, int written, IReadOnlyList<NameSpan>? spans)
    {
        for (var i = written; i < path.Count; i++)
        {
            if (MemberSpellings.CurrentOf(path[i]) is null)
                continue;
            yield return MemberSpellings.OldSpelling(
                path[i],
                spans is { } segments && i < segments.Count
                    ? segments[i].Start
                    : new SourceLocation(start.Line, start.Column + path.Skip(written).Take(i - written).Sum(segment => segment.Length + 1)));
        }
    }

    /// <summary>The written entries of a nested block, <c>Items: { length: 2 }</c>:
    /// each equality or comparison the parser built, its path, and where it
    /// stands. The parser keeps no count of the segments an entry writes, so
    /// only its last segment is read. An equality stands at the entry's
    /// start, and a comparison (<c>length: &gt; 1</c>) at its operator, just
    /// after the name and its colon, where the fix finds the name.</summary>
    private static IEnumerable<(IReadOnlyList<string> Path, SourceLocation At, int Parent, IReadOnlyList<NameSpan>? Spans)> NestedEntries(
        AstNode predicate) => predicate switch
    {
        // The block's own fold, and an entry's chain under either operator.
        BinaryExpr chain when ComparisonPatterns.IsChainOperator(chain.Operator)
            => NestedEntries(chain.Left).Concat(NestedEntries(chain.Right)),
        BinaryExpr { Operator: "==", Left: QualifiedIdentifierExpr { End: null } path } equality
            when path.Location == equality.Location
            => [(path.Parts, path.Location, path.Parts.Count - 1, path.PartSpans)],
        BinaryExpr { Operator: "<" or "<=" or ">" or ">=" or "!=", Left: QualifiedIdentifierExpr { End: null } path } comparison
            when path.Location == comparison.Location
            => [(path.Parts, path.Location, path.Parts.Count - 1, path.PartSpans)],
        _ => [],
    };

    /// <summary>Every colon-less field comparison in the module's verify blocks,
    /// in declaration order. Shared by <see cref="Analyze"/> and the
    /// <c>compile fix</c> colon-insertion rewrite.</summary>
    public static IReadOnlyList<Site> CollectColonlessSites(ModuleDecl module)
    {
        var sites = new List<Site>();
        foreach (var items in PatternLists(module))
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (ColonlessPath(items[i]) is not { } path)
                    continue;
                var joins = i > 0 && FieldOf(items[i - 1]) is { } before
                    && before.SequenceEqual(PathParts(path), StringComparer.Ordinal)
                    && TakesAJoin(items[i - 1], before);
                sites.Add(new Site(items[i], path, joins ? items[i - 1] : null));
            }
        }
        return sites;
    }

    /// <summary>
    /// Whether <c>&amp;&amp; &lt;op&gt; …</c> can follow the condition of
    /// <paramref name="item"/> on <paramref name="path"/> and mean "and": a
    /// colon-less comparison, or a chain that joins comparisons with
    /// <c>&amp;&amp;</c> only. After an <c>||</c> the join would bind to the
    /// last comparison alone, and after an entry that is a whole expression
    /// (<c>Total: &gt; 0 &amp;&amp; true</c>) the parser reads the rest of the
    /// chain as that expression (<see cref="ComparisonPatterns.FieldExpectationEntries"/>).
    /// </summary>
    private static bool TakesAJoin(VerifyPatternItem item, IReadOnlyList<string> path)
    {
        if (!item.ColonBound) return true;
        return item.Predicate is { } predicate && Comparisons(predicate);

        bool Comparisons(AstNode predicate) => predicate is BinaryExpr { Operator: "&&" } chain
            ? Comparisons(chain.Left) && Comparisons(chain.Right)
            : ComparisonPatterns.AsFieldComparison(predicate, path) is not null;
    }

    /// <summary>The left operand of a colon-less field comparison, or null.</summary>
    private static AstNode? ColonlessPath(VerifyPatternItem item) =>
        !item.ColonBound && item.Predicate is BinaryExpr cmp && IsComparison(cmp.Operator) && IsFieldPath(cmp.Left)
            ? cmp.Left
            : null;

    /// <summary>The field an item states a condition on: a comparison
    /// chain's (<c>Qty: &gt; 0</c>) or a colon-less comparison's
    /// (<c>Qty &gt; 0</c>). Null for a value equality, a nested block, and a
    /// whole-subject predicate.</summary>
    private static IReadOnlyList<string>? FieldOf(VerifyPatternItem item) =>
        item.BoundPath ?? (ColonlessPath(item) is { } path ? PathParts(path) : null);

    private static IReadOnlyList<string> PathParts(AstNode path) => path switch
    {
        IdentifierExpr id => [id.Name],
        QualifiedIdentifierExpr q => q.Parts,
        _ => [],
    };

    private static IEnumerable<VerifyPatternItem> PatternItems(ModuleDecl module) =>
        PatternLists(module).SelectMany(items => items);

    private static IEnumerable<IReadOnlyList<VerifyPatternItem>> PatternLists(ModuleDecl module)
    {
        foreach (var block in AllVerifyBlocks(module))
            foreach (var assertion in block.Assertions)
                if (assertion.Expected.PatternItems is { } items)
                    yield return items;
    }

    private static IEnumerable<VerifyBlock> AllVerifyBlocks(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    foreach (var b in fn.VerifyBlocks) yield return b;
                    break;
                case TypeAliasDecl a:
                    foreach (var b in a.VerifyBlocks) yield return b;
                    break;
                case ShapeDecl s when s.Transitions is not null:
                    foreach (var b in s.Transitions.VerifyBlocks) yield return b;
                    break;
                case EntityDecl e when e.Transitions is not null:
                    foreach (var b in e.Transitions.VerifyBlocks) yield return b;
                    break;
                case UnionDecl u when u.Transitions is not null:
                    foreach (var b in u.Transitions.VerifyBlocks) yield return b;
                    break;
            }
        }
    }

    private static bool IsComparison(string op) =>
        op is "<" or ">" or "<=" or ">=" or "==" or "!=";

    /// <summary>A bare field path — an identifier or a dotted name with no calls,
    /// indices, or operators. This is what distinguishes a single-field
    /// comparison (<c>Total &gt; 30</c>, migrated) from a whole-subject predicate
    /// (<c>Items.contains(x)</c>, left bare).</summary>
    private static bool IsFieldPath(AstNode node) => node switch
    {
        IdentifierExpr id => id.Name != "_",
        QualifiedIdentifierExpr => true,
        _ => false,
    };

    private static string PathText(AstNode node) => node switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        _ => "<field>",
    };

    /// <summary>A condition on one field without the field: a comparison
    /// (<c>&gt; 0</c>) or a chain of them (<c>&gt; 0 &amp;&amp; &lt; 10</c>).</summary>
    private static string ConditionText(AstNode predicate) =>
        predicate is BinaryExpr chain && ComparisonPatterns.IsChainOperator(chain.Operator)
            ? $"{ConditionText(chain.Left)} {chain.Operator} {ConditionText(chain.Right)}"
            : ComparisonText(predicate);

    private static string ComparisonText(AstNode predicate) =>
        predicate is BinaryExpr cmp
            ? $"{cmp.Operator} {CodeGen.TrulicExpressionFormatter.Format(cmp.Right)}"
            : "…";
}
