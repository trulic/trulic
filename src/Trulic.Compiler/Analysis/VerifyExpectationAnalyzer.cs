using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class VerifyExpectationAnalyzer
{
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

    private static bool TakesAJoin(VerifyPatternItem item, IReadOnlyList<string> path)
    {
        if (!item.ColonBound) return true;
        return item.Predicate is { } predicate && Comparisons(predicate);

        bool Comparisons(AstNode predicate) => predicate is BinaryExpr { Operator: "&&" } chain
            ? Comparisons(chain.Left) && Comparisons(chain.Right)
            : ComparisonPatterns.AsFieldComparison(predicate, path) is not null;
    }

    private static AstNode? ColonlessPath(VerifyPatternItem item) =>
        !item.ColonBound && item.Predicate is BinaryExpr cmp && IsComparison(cmp.Operator) && IsFieldPath(cmp.Left)
            ? cmp.Left
            : null;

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

    private static string ConditionText(AstNode predicate) =>
        predicate is BinaryExpr chain && ComparisonPatterns.IsChainOperator(chain.Operator)
            ? $"{ConditionText(chain.Left)} {chain.Operator} {ConditionText(chain.Right)}"
            : ComparisonText(predicate);

    private static string ComparisonText(AstNode predicate) =>
        predicate is BinaryExpr cmp
            ? $"{cmp.Operator} {CodeGen.TrulicExpressionFormatter.Format(cmp.Right)}"
            : "…";
}
