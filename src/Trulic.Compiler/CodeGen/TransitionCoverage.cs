using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// The coverage matrix of a <c>transitions</c> block (#744): what each command
/// does from each state. The Markdown page prints it as a table and the JSON
/// artifact as <c>transitionCoverage</c>, both from these cells.
/// <para>
/// The rows are <see cref="TransitionGraph.Entry"/> when a command enters from
/// <c>init</c>, then the governed union's states in declaration order. The
/// columns are the block's command names in order. A command that has no arrow
/// from <c>init</c> has no cell on the <c>init</c> row, and a creation command
/// none on a state's row. A cell lists its source's chain top down, without
/// an arrow an earlier unguarded arrow already takes, then the
/// <c>otherwise rejects</c> the chain falls through to. A cell with no arrow is
/// "not allowed". A cell is uncertified when the solver refused a
/// reachability row of an arrow in the chain, read from the run's uncertified
/// arrows under <see cref="DocVerificationStatus.Arrow"/> by the arrow's owner: the
/// transition's <see cref="TransitionChains.ChainOwner"/>, or for a
/// decorating block's arrow the union transition it was lent from, whose
/// block files the row.
/// </para>
/// </summary>
internal static class TransitionCoverage
{
    /// <summary>One arrow of a cell: its target, whether it keeps the state,
    /// its rendered guard, and its source as written where it is a pattern
    /// that binds (<c>Hold h</c>, #744 with #1241 D16), which the guard reads.</summary>
    internal sealed record Step(string Target, bool Unchanged, string? When, string? Pattern = null, bool Plain = false)
    {
        public IReadOnlyList<DocEvidenceReference> References { get; init; } = [];
        public IReadOnlyList<CheckClause> Checks { get; init; } = [];
        public string CheckScope { get; init; } = "";
    }

    /// <summary>What <see cref="Command"/> does from <see cref="State"/>.</summary>
    internal sealed record Cell(
        string State, string Command, IReadOnlyList<Step> Steps, string? Otherwise, bool Uncertified)
    {
        public bool Allowed => Steps.Count > 0;
    }

    /// <summary>The block's command names, in order of first declaration.</summary>
    internal static IReadOnlyList<string> Commands(TransitionsBlock block) =>
        block.Entries.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The matrix's rows: <see cref="TransitionGraph.Entry"/> when an arrow
    /// enters from <c>init</c>, then <paramref name="states"/>.
    /// </summary>
    internal static IReadOnlyList<string> Rows(TransitionsBlock block, IReadOnlyList<string> states) =>
        block.Entries.Any(entry => entry.Arrows.Any(arrow => arrow.FromInit))
            ? states.Prepend(TransitionGraph.Entry).ToList()
            : states;

    /// <summary>
    /// The cell of <paramref name="command"/> on <paramref name="state"/>, or
    /// null when the command takes no part in that row: a creation command
    /// on a state, or a state's command on <c>init</c>.
    /// <paramref name="target"/> is the host's module-qualified name, under
    /// which the arrow rows of its own transitions are filed;
    /// <paramref name="union"/> is the governed union with its
    /// module-qualified name, under which a decorating block's lent chains
    /// are filed (#744, Q5).
    /// </summary>
    internal static Cell? CellOf(
        TransitionsBlock block,
        string state,
        string command,
        string target,
        IReadOnlyCollection<string>? uncertifiedArrows,
        (UnionDecl Decl, string Target)? union = null, DocEvidenceReport? evidence = null)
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
                var to = arrow.EnteredCase ?? (arrow.TargetVariant is { } entered ? CommonEmitter.ResolveVariantName(entered) : state);
                steps.Add(new Step(
                    // An arrow entering a type case (#1241, D8) names the
                    // value it holds; the cell reads the state it enters.
                    to,
                    arrow.IsUnchanged,
                    arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null,
                    fromInit ? null : SourcePattern(arrow, state), TransitionChains.IsPlain(arrow))
                {
                    References = evidence?.At(owner, arrow.Location.Line, arrow.Location.Column) ?? [],
                    Checks = arrow.Checks,
                    CheckScope = CheckAnchor.TransitionScope(block, entry, arrow, state, to),
                });
                uncertified |= uncertifiedArrows is not null
                    && uncertifiedArrows.Contains(DocVerificationStatus.KeyFor(
                            owner, DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column));
            }
            if (otherwise is null && chain.Count > 0 && chain.All(arrow => arrow.Guard is not null)
                && entry.OtherwiseRejects is { } rejects)
            {
                otherwise = DocRejections.Text(rejects);
            }
        }
        return new Cell(state, command, steps, otherwise, uncertified);
    }

    /// <summary>The source of <paramref name="arrow"/> that leaves
    /// <paramref name="state"/>, as written, where it is a pattern that
    /// binds a name (#744 with #1241, D16); null where the source names the
    /// state alone.</summary>
    internal static string? SourcePattern(TransitionArrow arrow, string state) =>
        TransitionPatterns.SourceFor(arrow, state) is { } pattern && TransitionPatterns.Binds(pattern)
            ? TrulicExpressionFormatter.Format(pattern)
            : null;

    /// <summary>Every cell of the block over <paramref name="states"/>, row by row.</summary>
    internal static IEnumerable<Cell> Cells(
        TransitionsBlock block,
        IReadOnlyList<string> states,
        string target,
        IReadOnlyCollection<string>? uncertifiedArrows,
        (UnionDecl Decl, string Target)? union = null, DocEvidenceReport? evidence = null)
    {
        foreach (var state in Rows(block, states))
            foreach (var command in Commands(block))
                if (CellOf(block, state, command, target, uncertifiedArrows, union, evidence) is { } cell)
                    yield return cell;
    }

    /// <summary>
    /// The name <paramref name="entry"/>'s chain rows are filed under: the
    /// union transition a decorating block's entry was lent from, in the
    /// union's block, or the entry itself in <paramref name="block"/>.
    /// </summary>
    private static string OwnerOf(
        TransitionsBlock block, TransitionEntry entry, string target, (UnionDecl Decl, string Target)? union) =>
        union is { Decl.Transitions: { } own } governed
            && TransitionDecoration.LentEntry(entry, governed.Decl) is { } lent
            ? TransitionChains.ChainOwner(governed.Target, own, lent)
            : TransitionChains.ChainOwner(target, block, entry);

    /// <summary>
    /// The governed union of a shape's or an entity's block with its
    /// module-qualified name, as the chain generator files its rows, or null
    /// when the union is not declared in a module <paramref name="module"/>
    /// sees.
    /// </summary>
    internal static (UnionDecl Decl, string Target)? UnionOwner(
        UnionDecl stateUnion, ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        VariantDomains.TypeDeclaringModule(module, stateUnion.Name, moduleLookup) is { } declaring
            ? (stateUnion, declaring.Name + "." + stateUnion.Name)
            : null;
}
