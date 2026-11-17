using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Where a coverage reference leads (#1383): the source <c>verify</c> block
/// and the one-based row that a <see cref="DocEvidenceReference"/> names, or
/// its claim block. Each block of the model is named as the build names its
/// entries (<see cref="VerifyEntryNaming"/>), so a reference is found by its
/// whole identity and never parsed. A reference that no block names, or that
/// two name, gets no link.
/// </summary>
internal sealed class DocEvidenceLinks
{
    /// <summary>The row or claim a reference leads to: the module page, the
    /// anchor on it, and the text of the link.</summary>
    internal sealed record Destination(string Module, string Anchor, string Text);

    private readonly Dictionary<DocEvidenceReference, Destination?> _destinations = new();
    private readonly HashSet<(string Module, string Anchor)> _linked = new();
    private readonly Dictionary<DocOutcomeId, DocOutcomeEvidence> _outcomes = new();
    private readonly HashSet<string> _measured = new(StringComparer.Ordinal);

    internal static DocEvidenceLinks Of(DocSystem docs)
    {
        var links = new DocEvidenceLinks();
        foreach (var module in docs.Modules)
        {
            foreach (var alias in module.Types)
                links.Add(module.Name, CheckOwners.CheckTarget(module.Name, alias.Name), Base("types", alias.Name), alias.Name,
                    alias.Verifications, [], VerifyEntryNaming.AliasEntryName);
            foreach (var union in module.Unions)
                links.Add(module.Name, Base("unions", union.Name), union.Name, union.TransitionGraph);
            foreach (var shape in module.Shapes)
                links.Add(module.Name, Base("shapes", shape.Name), shape.Name, shape.TransitionGraph);
            foreach (var entity in module.Entities)
                links.Add(module.Name, Base("entities", entity.Name), entity.Name, entity.TransitionGraph);
            foreach (var function in module.Functions)
                links.Add(module.Name, module.Name + "." + function.Name, Base("functions", function.Name), function.Name,
                    function.Verifications, function.ForallClaims, VerifyEntryNaming.EntryName);
        }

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
                DocRule.Table table => table.Rows.Select(row => row.Outcome),
                DocRule.Cases cases => cases.Arms.Select(arm => arm.Outcome),
                _ => [],
            })
            .SelectMany(outcome => links.Outcome(outcome)?.References ?? []);
        foreach (var reference in cells.SelectMany(cell => cell.Arrows).SelectMany(arrow => arrow.References).Concat(rules))
            if (links.Find(reference) is { } destination)
                links._linked.Add((destination.Module, destination.Anchor));
        return links;
    }

    /// <summary>Whether the build measured the outcomes of <paramref name="owner"/>.</summary>
    internal bool Measured(string owner) => _measured.Contains(owner);

    /// <summary>The evidence the build measured for <paramref name="outcome"/>,
    /// or null when it recorded no such outcome.</summary>
    internal DocOutcomeEvidence? Outcome(DocOutcomeId outcome) => _outcomes.TryGetValue(outcome, out var evidence) ? evidence : null;

    /// <summary>Where <paramref name="reference"/> leads, or null when no
    /// block, or more than one, names it.</summary>
    internal Destination? Find(DocEvidenceReference reference) =>
        _destinations.TryGetValue(reference, out var destination) ? destination : null;

    /// <summary>The anchor a row or claim carries when a reference leads to it, or null.</summary>
    internal string? AnchorAt(string module, string anchor) => _linked.Contains((module, anchor)) ? anchor : null;

    /// <summary>The anchor of a declaration, as its labelled checks use it (<see cref="CheckAnchor"/>).</summary>
    internal static string Base(string kind, string declaration) => $"/{kind}/{declaration}";

    internal static string RowAnchor(string declaration, int block, int row) => $"{declaration}/verify/{block + 1}/row/{row + 1}";

    internal static string ClaimAnchor(string declaration, int claim) => $"{declaration}/forall/{claim + 1}";

    private void Add(string module, string anchorBase, string host, DocTransitionGraph? graph)
    {
        if (graph is not null)
            Add(module, module + "." + host, anchorBase, host, graph.Verifications, graph.ForallClaims, VerifyEntryNaming.EntryName);
    }

    private void Add(string module, string target, string anchorBase, string owner,
        IReadOnlyList<DocVerification> verifications, IReadOnlyList<DocForallClaim> claims, Func<string, string, int, int, string> entryName)
    {
        for (var block = 0; block < verifications.Count; block++)
        {
            var verification = verifications[block];
            for (var row = 0; row < verification.Assertions.Count; row++)
                Put(new(target, entryName(owner, verification.Name, row, verification.Assertions.Count), DocEvidenceReferenceKind.Row),
                    new(module, RowAnchor(anchorBase, block, row), $"\"{verification.Name}\", row {row + 1}"));
        }
        for (var claim = 0; claim < claims.Count; claim++)
        {
            var entry = VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, owner, claims[claim].Name);
            var anchor = ClaimAnchor(anchorBase, claim);
            Put(new(target, entry, DocEvidenceReferenceKind.Proof), new(module, anchor, $"\"{claims[claim].Name}\", proof"));
            Put(new(target, entry, DocEvidenceReferenceKind.Sampled), new(module, anchor, $"\"{claims[claim].Name}\", sampled"));
        }
    }

    /// <summary>Records a destination; a second block that names the same
    /// reference leaves it with none, as the analysis refuses such labels.</summary>
    private void Put(DocEvidenceReference reference, Destination destination) =>
        _destinations[reference] = _destinations.ContainsKey(reference) ? null : destination;
}
