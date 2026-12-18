using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class TransitionCoverage
{
    internal sealed record Step(string Target, bool Unchanged, string? When, string? Pattern = null, bool Plain = false)
    {
        public IReadOnlyList<DocEvidenceReference> References { get; init; } = [];
        public IReadOnlyList<BoundCheck> Checks { get; init; } = [];
        public string CheckScope { get; init; } = "";
    }

    internal sealed record Cell(
        string State, string Command, IReadOnlyList<Step> Steps, string? Otherwise, bool Uncertified)
    {
        public bool Allowed => Steps.Count > 0;
    }

    internal static IReadOnlyList<string> Commands(BoundTransitions block) =>
        block.Entries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).ToList();

    internal static IReadOnlyList<string> Rows(BoundTransitions block, IReadOnlyList<string> states) =>
        block.Entries.Any(entry => entry.Arrows.Any(arrow => arrow.FromInit))
            ? states.Prepend(TransitionGraph.Entry).ToList()
            : states;

    internal static Cell? CellOf(
        BoundTransitions block,
        string state,
        string command,
        string target,
        TransitionTargets.EnteredCases entered,
        IReadOnlyCollection<string>? uncertifiedArrows,
        (BoundUnionDecl Decl, string Target)? union,
        DocEvidenceReport? evidence,
        Func<BoundExpr, string> rejectionText,
        Func<BoundExpr, string> disclose)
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
            var owner = block.ChainOwnerOf(target, entry, union);
            var chain = entry.Chain(source)
                .Where(arrow => !entry.ArmShadowed(arrow, source))
                .ToList();
            foreach (var arrow in chain)
            {
                var to = entered.Of(arrow) ?? arrow.TargetState ?? state;
                steps.Add(new Step(
                    to,
                    arrow.IsUnchanged,
                    arrow.Guard is { } guard ? disclose(guard) : null,
                    fromInit ? null : SourcePattern(arrow, state), arrow.IsPlain(entered))
                {
                    References = evidence?.At(owner, arrow.Location.Line, arrow.Location.Column, state) ?? [],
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
                otherwise = rejectionText(rejects);
            }
        }
        return new Cell(state, command, steps, otherwise, uncertified);
    }

    internal static string? SourcePattern(BoundTransitionArrow arrow, string state) => arrow.BindingSourceSpelling(state);

    internal static IEnumerable<Cell> Cells(
        BoundTransitions block,
        IReadOnlyList<string> states,
        string target,
        TransitionTargets.EnteredCases entered,
        IReadOnlyCollection<string>? uncertifiedArrows,
        (BoundUnionDecl Decl, string Target)? union,
        DocEvidenceReport? evidence,
        Func<BoundExpr, string> rejectionText,
        Func<BoundExpr, string> disclose)
    {
        foreach (var state in Rows(block, states))
            foreach (var command in Commands(block))
                if (CellOf(block, state, command, target, entered, uncertifiedArrows, union, evidence, rejectionText, disclose) is { } cell)
                    yield return cell;
    }

    /// <summary>The union a block over <paramref name="governed"/> moves, with the target its own transitions are
    /// keyed by; null when the block moves no union.</summary>
    internal static (BoundUnionDecl Decl, string Target)? UnionOwner(BoundTypeDeclaration? governed, BoundUnionDecl? union) =>
        governed is not null && union is not null ? (union, governed.ModuleName + "." + union.Name) : null;
}
