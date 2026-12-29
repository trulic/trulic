using Trulic.Compiler.Docs;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CodeGen;

internal sealed class DocEvidenceLinks
{
    internal sealed record Destination(string Module, string Anchor, string Text, DocAssertion? Row = null,
        int Block = 0, int Index = 0);

    private readonly Dictionary<DocEvidenceReference, Destination?> _destinations = new();
    private readonly HashSet<(string Module, string Anchor)> _linked = new();
    private readonly Dictionary<DocOutcomeId, DocOutcomeEvidence> _outcomes = new();
    private readonly HashSet<string> _measured = new(StringComparer.Ordinal);

    internal static DocEvidenceLinks Of(DocSystem docs)
    {
        var links = new DocEvidenceLinks();
        foreach (var module in docs.Modules)
            foreach (var host in DocVerifyHost.Of(module))
                links.Add(module.Name, host);

        foreach (var owner in docs.Modules.SelectMany(module => module.OutcomeOwners))
        {
            if (owner.Evidence is not { } evidence)
                continue;
            links._measured.Add(owner.Target);
            foreach (var outcome in evidence.Outcomes)
                links._outcomes[outcome.Id] = outcome;
        }

        var cells = docs.Modules.SelectMany(module => new[]
        {
            module.Unions.Select(union => union.TransitionCoverage),
            module.Shapes.Select(shape => shape.TransitionCoverage),
            module.Entities.Select(entity => entity.TransitionCoverage),
        }.SelectMany(coverage => coverage)).OfType<DocTransitionCoverage>().SelectMany(coverage => coverage.Cells);
        var rules = docs.Modules.SelectMany(module => module.Functions).Select(function => function.Rule)
            .SelectMany(rule => rule switch
            {
                DocRule.Conditional conditional => [conditional.ThenOutcome, conditional.ElseOutcome],
                DocRule.Table table => table.Rows.Select(row => row.Outcome),
                DocRule.Cases cases => cases.Arms.Select(arm => arm.Outcome),
                _ => [],
            })
            .SelectMany(outcome => links.Outcome(outcome)?.References ?? []);
        var catches = docs.Modules.SelectMany(module => module.Evidence?.Variants ?? []).SelectMany(variant => variant.CaughtBy ?? []);
        var seeds = docs.Modules.SelectMany(m => m.PolicyQuestions.Select(q => q.SourceExample));
        var summaries = docs.Modules.SelectMany(DocumentationMarkdownEmitter.SummaryReferences);
        foreach (var reference in cells.SelectMany(cell => cell.Arrows).SelectMany(arrow => arrow.References).Concat(rules).Concat(catches).Concat(summaries).Concat(seeds))
            if (links.Find(reference) is { } destination)
                links._linked.Add((destination.Module, destination.Anchor));
        return links;
    }

    internal bool Measured(string owner) => _measured.Contains(owner);

    internal DocOutcomeEvidence? Outcome(DocOutcomeId outcome) => _outcomes.TryGetValue(outcome, out var evidence) ? evidence : null;

    internal Destination? Find(DocEvidenceReference reference) =>
        _destinations.TryGetValue(reference, out var destination) ? destination : null;

    internal string? AnchorAt(string module, string anchor) => _linked.Contains((module, anchor)) ? anchor : null;

    internal static string Base(string kind, string declaration) => $"/{kind}/{declaration}";

    internal static string BlockAnchor(string declaration, int block) => $"{declaration}/verify/{block + 1}";

    internal static string RowAnchor(string declaration, int block, int row) => $"{BlockAnchor(declaration, block)}/row/{row + 1}";

    internal static string ClaimAnchor(string declaration, int claim) => $"{declaration}/forall/{claim + 1}";

    private void Add(string module, DocVerifyHost host)
    {
        var anchorBase = Base(host.Section, host.Name);
        var verifications = host.Verifications;
        var claims = host.ForallClaims;
        for (var block = 0; block < verifications.Count; block++)
        {
            var verification = verifications[block];
            for (var row = 0; row < verification.Assertions.Count; row++)
                if (verification.Assertions[row].Example is { } example)
                    Put(example.Reference, new(module, RowAnchor(anchorBase, block, row),
                        $"\"{verification.Name}\", row {row + 1}", verification.Assertions[row], block + 1, row + 1));
        }
        for (var claim = 0; claim < claims.Count; claim++)
        {
            var entry = host.ClaimEntry(claims[claim]);
            var anchor = ClaimAnchor(anchorBase, claim);
            Put(new(host.Target, entry, DocEvidenceReferenceKind.Proof), new(module, anchor, $"\"{claims[claim].Name}\", proof"));
            Put(new(host.Target, entry, DocEvidenceReferenceKind.Sampled), new(module, anchor, $"\"{claims[claim].Name}\", sampled"));
        }
    }

    private void Put(DocEvidenceReference reference, Destination destination) =>
        _destinations[reference] = _destinations.ContainsKey(reference) ? null : destination;
}
