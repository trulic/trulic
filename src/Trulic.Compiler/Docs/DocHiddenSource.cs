using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

/// <summary>The written values of a module that a page hides: in each verify row (<see cref="DocRedaction.HiddenIn"/>),
/// in the filter of each claim (<see cref="DocRedaction.HidesFilter"/>) and in each definition
/// (<see cref="DocRedaction.HiddenValues"/>). A diagnostic that quotes source shows
/// <see cref="DocRedaction.Placeholder"/> in their place, so its help discloses no more than the guide.</summary>
internal sealed class DocHiddenSource(IReadOnlyList<BoundModule> system)
{
    private DocRedaction? _redaction;
    private readonly Dictionary<ParsedModule, HashSet<SyntaxNode>> _byModule = new(RejectionSites.ReferenceComparer<ParsedModule>.Instance);

    /// <summary>The values of <paramref name="module"/> that a page hides.</summary>
    public HashSet<SyntaxNode> Of(ParsedModule module)
    {
        lock (_byModule)
        {
            if (_byModule.TryGetValue(module, out var known))
                return known;
            var hidden = new HashSet<SyntaxNode>(RejectionSites.ReferenceComparer<SyntaxNode>.Instance);
            if (system.FirstOrDefault(bound => ReferenceEquals(bound.Syntax, module)) is { } owner)
            {
                _redaction ??= DocRedaction.ForBoundModules(system);
                foreach (var declaration in owner.Declarations)
                {
                    if (_redaction.HiddenValues(owner, declaration) is { } values)
                        hidden.UnionWith(values);
                    foreach (var claim in declaration.Claims.Where(claim => _redaction.HidesFilter(owner, declaration, claim)))
                        hidden.Add(claim.Where!.Syntax);
                    foreach (var row in declaration.VerificationRows())
                        if (_redaction.HiddenIn(owner, declaration, row) is { } inRow)
                            hidden.UnionWith(inRow);
                }
            }
            return _byModule[module] = hidden;
        }
    }

    /// <summary>The parts of <paramref name="declaration"/> that a page hides (<see cref="DocRedaction.HiddenInRule"/>), or
    /// null when it hides none.</summary>
    public HashSet<SyntaxNode>? InRule(BoundModule module, BoundDecl declaration)
    {
        lock (_byModule)
            return (_redaction ??= DocRedaction.ForBoundModules(system)).HiddenInRule(module, declaration) is { Count: > 0 } hidden ? hidden : null;
    }

    /// <summary>The spelling of <paramref name="node"/> with each value that a page hides replaced.</summary>
    public string Spell(ParsedModule module, BoundNode node)
    {
        var hidden = Of(module);
        return hidden.Count == 0 ? SyntaxSpelling.Spell(node.Syntax)
            : Hides(hidden, node.Syntax) ? DocRedaction.Placeholder
            : DocBoundSpelling.Format(node, hidden);
    }

    /// <summary>Whether a page hides <paramref name="node"/>, itself or as part of a hidden value.</summary>
    public static bool Hides(HashSet<SyntaxNode> hidden, SyntaxNode node)
    {
        for (var at = node; at is not null; at = at.Parent)
            if (hidden.Contains(at))
                return true;
        return false;
    }
}
