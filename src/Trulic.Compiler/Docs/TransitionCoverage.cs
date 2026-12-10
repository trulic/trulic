using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

internal static class TransitionCoverage
{
    internal sealed record Step(string Target, bool Unchanged, string? When, string? Pattern = null, bool Plain = false)
    {
        public IReadOnlyList<DocEvidenceReference> References { get; init; } = [];
        public IReadOnlyList<CheckClause> Checks { get; init; } = [];
        public string CheckScope { get; init; } = "";
    }

    internal sealed record Cell(
        string State, string Command, IReadOnlyList<Step> Steps, string? Otherwise, bool Uncertified)
    {
        public bool Allowed => Steps.Count > 0;
    }

    internal static IReadOnlyList<string> Commands(TransitionsBlock block) =>
        block.Entries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).ToList();

    internal static IReadOnlyList<string> Rows(TransitionsBlock block, IReadOnlyList<string> states) =>
        block.Entries.Any(entry => entry.Arrows.Any(arrow => arrow.FromInit))
            ? states.Prepend(TransitionGraph.Entry).ToList()
            : states;

    internal static Cell? CellOf(
        TransitionsBlock block,
        string state,
        string command,
        string target,
        TransitionTargets.EnteredCases entered,
        IReadOnlyCollection<string>? uncertifiedArrows,
        (UnionDecl Decl, string Target)? union = null,
        DocEvidenceReport? evidence = null,
        Func<AstNode, string?>? rejectionErrorOf = null)
    {
        var fromInit = string.Equals(state, TransitionGraph.Entry, StringComparison.Ordinal);
        var entries = block.Entries
            .Where(entry => string.Equals(entry.Name, command, StringComparison.Ordinal)
                && entry.Arrows.Any(arrow => arrow.FromInit == fromInit))
            .ToList();
        if (entries.Count == 0)
            return null;

        var source = fromInit ? TransitionChains.Init : state;
        var steps = new List<Step>();
        string? otherwise = null;
        var uncertified = false;
        foreach (var entry in entries)
        {
            var owner = OwnerOf(block, entry, target, union);
            var chain = TransitionChains.Chain(entry, source)
                .Where(arrow => !TransitionChains.ArmShadowed(entry, arrow, source))
                .ToList();
            foreach (var arrow in chain)
            {
                var to = entered.Of(arrow) ?? (arrow.TargetVariant is { } written ? TransitionGraph.ResolveVariantName(written) : state);
                steps.Add(new Step(
                    to,
                    arrow.IsUnchanged,
                    arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                    fromInit ? null : SourcePattern(arrow, state), TransitionChains.IsPlain(arrow, cases: entered))
                {
                    References = evidence?.At(owner, arrow.Location.Line, arrow.Location.Column) ?? [],
                    Checks = arrow.Checks,
                    CheckScope = CheckAnchor.TransitionScope(block, entry, arrow, state, to, entered),
                });
                uncertified |= uncertifiedArrows is not null
                    && uncertifiedArrows.Contains(DocVerificationStatus.KeyFor(
                            owner, DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column));
            }
            if (otherwise is null && chain.Count > 0 && chain.All(arrow => arrow.Guard is not null)
                && entry.OtherwiseRejects is { } rejects)
            {
                otherwise = DocRejections.Text(rejects, rejectionErrorOf);
            }
        }
        return new Cell(state, command, steps, otherwise, uncertified);
    }

    internal static string? SourcePattern(TransitionArrow arrow, string state) =>
        TransitionPatterns.SourceFor(arrow, state) is { } pattern && TransitionPatterns.Binds(pattern)
            ? TrulicExpressionFormatter.Format(pattern)
            : null;

    internal static IEnumerable<Cell> Cells(
        TransitionsBlock block,
        IReadOnlyList<string> states,
        string target,
        TransitionTargets.EnteredCases entered,
        IReadOnlyCollection<string>? uncertifiedArrows,
        (UnionDecl Decl, string Target)? union = null,
        DocEvidenceReport? evidence = null,
        Func<AstNode, string?>? rejectionErrorOf = null)
    {
        foreach (var state in Rows(block, states))
            foreach (var command in Commands(block))
                if (CellOf(block, state, command, target, entered, uncertifiedArrows, union, evidence, rejectionErrorOf) is { } cell)
                    yield return cell;
    }

    private static string OwnerOf(
        TransitionsBlock block, TransitionEntry entry, string target, (UnionDecl Decl, string Target)? union) =>
        union is { Decl.Transitions: { } own } governed
            && TransitionDecoration.LentEntry(entry, governed.Decl) is { } lent
            ? TransitionChains.ChainOwner(governed.Target, own, lent)
            : TransitionChains.ChainOwner(target, block, entry);

    internal static (UnionDecl Decl, string Target)? UnionOwner(
        UnionDecl stateUnion, ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        VariantDomains.TypeDeclaringModule(module, stateUnion.Name, moduleLookup) is { } declaring
            ? (stateUnion, declaring.Name + "." + stateUnion.Name)
            : null;
}
