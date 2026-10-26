using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Every <c>verify</c> label must name its own verification entry
/// (<see cref="DiagnosticCodes.DuplicateVerifyLabel"/>, #922). A label names
/// the block's entry, so two blocks that name one entry would reach every
/// consumer of entry names — reports, the proof cache, the editor's state
/// store, the mutation step — as one claim. Two rules, both
/// reported on each colliding block, as <see cref="CheckLabelAnalyzer"/> does
/// for check labels:
/// <list type="bullet">
/// <item>The labels of one declaration are one namespace: a function's blocks
/// with or without <c>forall</c>, a type alias's, a shape's or entity's
/// transitions, a projection's. An identical label is refused even across the
/// two block kinds, whose entries are prefixed apart.</item>
/// <item>Different labels that name the same entry are refused too. The entry
/// is the name the emitters write, from <see cref="VerifyEntryNaming"/>: a
/// forall claim maps punctuation to <c>_</c>, a verify row drops it, and a
/// block of more than one row suffixes <c>_Case{n}</c>. The entry joins owner
/// and label with <c>_</c>, so two declarations can name one entry, and this
/// rule spans the module.</item>
/// </list>
/// </summary>
public static class VerifyLabelAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var blocks = Blocks(module)
            .OrderBy(b => b.Location.Line).ThenBy(b => b.Location.Column)
            .ToList();
        var diagnostics = new List<Diagnostic>();

        // Rule 1: one label twice on one declaration.
        var labelCounts = blocks
            .GroupBy(b => (b.OwnerIndex, b.Label))
            .ToDictionary(g => g.Key, g => g.Count());
        // Rule 2: different labels, or one label on two declarations, that
        // name one entry.
        var byEntry = new Dictionary<string, List<Block>>(System.StringComparer.Ordinal);
        foreach (var block in blocks)
            foreach (var entry in block.Entries.Distinct(System.StringComparer.Ordinal))
            {
                if (!byEntry.TryGetValue(entry, out var holders))
                    byEntry[entry] = holders = new List<Block>();
                holders.Add(block);
            }

        foreach (var block in blocks)
        {
            if (labelCounts[(block.OwnerIndex, block.Label)] > 1)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateVerifyLabel,
                    $"verify label '{block.Label}' is declared more than once on {block.Owner}; the verify "
                    + "labels of one declaration, with or without `forall`, must be unique because each "
                    + "names one verification entry — rename one",
                    DiagnosticSeverity.Error,
                    block.Location));
            }

            foreach (var entry in block.Entries.Distinct(System.StringComparer.Ordinal))
            {
                var others = byEntry[entry]
                    .Where(other => !(other.OwnerIndex == block.OwnerIndex && other.Label == block.Label))
                    .ToList();
                if (others.Count == 0)
                    continue;
                var named = string.Join(" and ", others.Select(o => $"'{o.Label}' on {o.Owner}"));
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateVerifyLabel,
                    $"verify label '{block.Label}' on {block.Owner} names the verification entry `{entry}`, "
                    + $"as verify label {named} {(others.Count == 1 ? "does" : "do")}; labels that name the "
                    + "same entry would merge two claims into one — rename one",
                    DiagnosticSeverity.Error,
                    block.Location));
                // One report per block: its first shared entry is enough to
                // name the labels to rename.
                break;
            }
        }

        return diagnostics;
    }

    private sealed record Block(
        int OwnerIndex, string Owner, string Label, SourceLocation Location, IReadOnlyList<string> Entries);

    /// <summary>Every verify block in the module with the entry names the
    /// emitters give it. The four carriers are the AST's, the same set
    /// <c>EveryAstNodeCarryingVerifyBlocks_IsAnOwnerThisWalkReads</c> pins: a
    /// function, a type alias, a transitions block (reached through its shape
    /// or entity) and a projection.</summary>
    private static IEnumerable<Block> Blocks(ModuleDecl module)
    {
        for (var index = 0; index < module.Declarations.Count; index++)
        {
            switch (module.Declarations[index])
            {
                case FunctionDecl fn:
                {
                    var owner = $"function `{fn.Name}`";
                    foreach (var b in fn.VerifyBlocks)
                        yield return new Block(index, owner, b.Name, b.Location, RowEntries(b, (i, n) =>
                            VerifyEntryNaming.EntryName(fn.Name, b.Name, i, n)));
                    foreach (var b in fn.ForallBlocks)
                        yield return new Block(index, owner, b.Name, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fn.Name, b.Name)]);
                    break;
                }
                case TypeAliasDecl alias:
                    foreach (var b in alias.VerifyBlocks)
                        yield return new Block(index, $"type alias `{alias.Name}`", b.Name, b.Location,
                            RowEntries(b, (i, n) => VerifyEntryNaming.AliasEntryName(alias.Name, b.Name, i, n)));
                    break;
                case ShapeDecl { Transitions: { } transitions } shape:
                    foreach (var b in transitions.VerifyBlocks)
                        yield return new Block(index, $"the transitions of shape `{shape.Name}`", b.Name, b.Location,
                            RowEntries(b, (i, n) => VerifyEntryNaming.EntryName(shape.Name, b.Name, i, n)));
                    foreach (var b in transitions.ForallBlocks)
                        yield return new Block(index, $"the transitions of shape `{shape.Name}`", b.Name, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, shape.Name, b.Name)]);
                    break;
                case EntityDecl { Transitions: { } transitions } entity:
                    foreach (var b in transitions.VerifyBlocks)
                        yield return new Block(index, $"the transitions of entity `{entity.Name}`", b.Name,
                            b.Location,
                            RowEntries(b, (i, n) => VerifyEntryNaming.EntryName(entity.Name, b.Name, i, n)));
                    foreach (var b in transitions.ForallBlocks)
                        yield return new Block(index, $"the transitions of entity `{entity.Name}`", b.Name, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, entity.Name, b.Name)]);
                    break;
                case UnionDecl { Transitions: { } transitions } union:
                    foreach (var b in transitions.VerifyBlocks)
                        yield return new Block(index, $"the transitions of union `{union.Name}`", b.Name, b.Location,
                            RowEntries(b, (i, n) => VerifyEntryNaming.EntryName(union.Name, b.Name, i, n)));
                    foreach (var b in transitions.ForallBlocks)
                        yield return new Block(index, $"the transitions of union `{union.Name}`", b.Name, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, union.Name, b.Name)]);
                    break;
                case ProjectionDecl projection:
                    foreach (var b in projection.VerifyBlocks)
                        yield return new Block(index, $"projection `{projection.Name}`", b.Name, b.Location,
                            RowEntries(b, (i, n) => VerifyEntryNaming.EntryName(projection.Name, b.Name, i, n)));
                    break;
            }
        }
    }

    /// <summary>One entry per row, as the manifest emits a verify block.</summary>
    private static List<string> RowEntries(VerifyBlock block, System.Func<int, int, string> name) =>
        Enumerable.Range(0, block.Assertions.Count).Select(i => name(i, block.Assertions.Count)).ToList();
}
