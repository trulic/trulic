using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public static class VerifyLabelAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        return module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? Analyze(syntax)
            : [];
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleSyntax module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        return AnalyzeBlocks(Blocks(module));
    }

    private static List<Diagnostic> AnalyzeBlocks(IEnumerable<Block> rawBlocks)
    {
        var blocks = rawBlocks
            .OrderBy(b => b.Location.Line).ThenBy(b => b.Location.Column)
            .ToList();
        var diagnostics = new List<Diagnostic>();

        // Rule 1: one label twice on one declaration.
        var labelCounts = blocks
            .GroupBy(b => (b.OwnerIndex, b.Label))
            .ToDictionary(g => g.Key, g => g.Count());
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
                break;
            }
        }

        return diagnostics;
    }

    private sealed record Block(
        int OwnerIndex, string Owner, string Label, SourceLocation Location, IReadOnlyList<string> Entries);

    private static IEnumerable<Block> Blocks(ModuleSyntax module)
    {
        for (var index = 0; index < module.Declarations.Count; index++)
        {
            switch (module.Declarations[index])
            {
                case FunctionDeclarationSyntax fn:
                {
                    var fnName = fn.Name ?? "";
                    var owner = $"function `{fnName}`";
                    foreach (var b in fn.VerifyBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, owner, label, b.Location, RowEntries(b.Assertions.Count, (i, n) =>
                            VerifyEntryNaming.EntryName(fnName, label, i, n)));
                    }
                    foreach (var b in fn.ForallBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, owner, label, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fnName, label)]);
                    }
                    break;
                }
                case TypeAliasDeclarationSyntax alias:
                {
                    var aliasName = alias.Name ?? "";
                    foreach (var b in alias.VerifyBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"type alias `{aliasName}`", label, b.Location,
                            RowEntries(b.Assertions.Count, (i, n) => VerifyEntryNaming.AliasEntryName(aliasName, label, i, n)));
                    }
                    break;
                }
                case ShapeDeclarationSyntax { Transitions: { } transitions } shape:
                {
                    var name = shape.Name ?? "";
                    foreach (var b in transitions.VerifyBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"the transitions of shape `{name}`", label, b.Location,
                            RowEntries(b.Assertions.Count, (i, n) => VerifyEntryNaming.EntryName(name, label, i, n)));
                    }
                    foreach (var b in transitions.ForallBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"the transitions of shape `{name}`", label, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, name, label)]);
                    }
                    break;
                }
                case EntityDeclarationSyntax { Transitions: { } transitions } entity:
                {
                    var name = entity.Name ?? "";
                    foreach (var b in transitions.VerifyBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"the transitions of entity `{name}`", label, b.Location,
                            RowEntries(b.Assertions.Count, (i, n) => VerifyEntryNaming.EntryName(name, label, i, n)));
                    }
                    foreach (var b in transitions.ForallBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"the transitions of entity `{name}`", label, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, name, label)]);
                    }
                    break;
                }
                case UnionDeclarationSyntax { Transitions: { } transitions } union:
                {
                    var name = union.Name ?? "";
                    foreach (var b in transitions.VerifyBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"the transitions of union `{name}`", label, b.Location,
                            RowEntries(b.Assertions.Count, (i, n) => VerifyEntryNaming.EntryName(name, label, i, n)));
                    }
                    foreach (var b in transitions.ForallBlocks)
                    {
                        var label = b.Name ?? "";
                        yield return new Block(index, $"the transitions of union `{name}`", label, b.Location,
                            [VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, name, label)]);
                    }
                    break;
                }
            }
        }
    }

    private static List<string> RowEntries(int count, System.Func<int, int, string> name) =>
        Enumerable.Range(0, count).Select(i => name(i, count)).ToList();
}
