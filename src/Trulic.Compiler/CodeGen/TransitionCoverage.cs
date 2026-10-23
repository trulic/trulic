using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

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
/// reachability row of an arrow in the chain, read from the status map under
/// <see cref="DocVerificationStatus.Arrow"/>.
/// </para>
/// </summary>
internal static class TransitionCoverage
{
    /// <summary>One arrow of a cell: its target, whether it keeps the state, and its rendered guard.</summary>
    internal sealed record Step(string Target, bool Unchanged, string? When);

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
    /// which the arrow rows of its transitions are filed.
    /// </summary>
    internal static Cell? CellOf(
        TransitionsBlock block,
        string state,
        string command,
        string target,
        IReadOnlyDictionary<string, string>? verificationStatus)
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
            var chain = TransitionChains.Chain(entry, source)
                .Where(arrow => !TransitionChains.ArmShadowed(entry, arrow, source))
                .ToList();
            foreach (var arrow in chain)
            {
                steps.Add(new Step(
                    arrow.TargetVariant is { } to ? CommonEmitter.ResolveVariantName(to) : state,
                    arrow.IsUnchanged,
                    arrow.Guard is { } guard ? TrulicExpressionFormatter.Format(guard) : null));
                uncertified |= verificationStatus is not null
                    && verificationStatus.TryGetValue(
                        DocVerificationStatus.KeyFor(
                            target + "." + entry.Name, DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column),
                        out var status)
                    && status == DocVerificationStatus.Uncertified;
            }
            if (otherwise is null && chain.Count > 0 && chain.All(arrow => arrow.Guard is not null)
                && entry.OtherwiseRejects is { } rejects)
            {
                otherwise = TrulicExpressionFormatter.Format(rejects);
            }
        }
        return new Cell(state, command, steps, otherwise, uncertified);
    }

    /// <summary>Every cell of the block over <paramref name="states"/>, row by row.</summary>
    internal static IEnumerable<Cell> Cells(
        TransitionsBlock block,
        IReadOnlyList<string> states,
        string target,
        IReadOnlyDictionary<string, string>? verificationStatus)
    {
        foreach (var state in Rows(block, states))
            foreach (var command in Commands(block))
                if (CellOf(block, state, command, target, verificationStatus) is { } cell)
                    yield return cell;
    }
}
