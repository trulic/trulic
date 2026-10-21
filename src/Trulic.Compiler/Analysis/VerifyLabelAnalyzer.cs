using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>verify</c> labels of one declaration are one namespace
/// (<see cref="DiagnosticCodes.DuplicateVerifyLabel"/>, #922): a function's
/// blocks with or without <c>forall</c>, a type alias's, a shape's or
/// entity's transitions, and a projection's. A label names the block's
/// verification entry, so two blocks with one label would reach every
/// consumer of entry names — reports, the proof-status sidecar, the editor's
/// state store, <c>compile mutate</c> — as one claim. Every colliding block is
/// reported, as <see cref="CheckLabelAnalyzer"/> does for check labels.
/// </summary>
public static class VerifyLabelAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var (owner, blocks) in Owners(module))
            Report(owner, blocks, diagnostics);
        return diagnostics;
    }

    /// <summary>Every declaration that carries verify blocks, with the words
    /// the message names it by. The four carriers are the AST's, the same set
    /// <c>EveryAstNodeCarryingVerifyBlocks_IsAnOwnerThisWalkReads</c> pins:
    /// a function, a type alias, a transitions block (reached through its
    /// shape or entity) and a projection.</summary>
    private static IEnumerable<(string Owner, IEnumerable<(string Name, SourceLocation Location)> Blocks)> Owners(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn:
                    yield return ($"function `{fn.Name}`",
                        fn.VerifyBlocks.Select(b => (b.Name, b.Location))
                            .Concat(fn.ForallBlocks.Select(b => (b.Name, b.Location))));
                    break;
                case TypeAliasDecl alias:
                    yield return ($"type alias `{alias.Name}`", alias.VerifyBlocks.Select(b => (b.Name, b.Location)));
                    break;
                case ShapeDecl { Transitions: { } transitions } shape:
                    yield return ($"the transitions of shape `{shape.Name}`",
                        transitions.VerifyBlocks.Select(b => (b.Name, b.Location)));
                    break;
                case EntityDecl { Transitions: { } transitions } entity:
                    yield return ($"the transitions of entity `{entity.Name}`",
                        transitions.VerifyBlocks.Select(b => (b.Name, b.Location)));
                    break;
                case ProjectionDecl projection:
                    yield return ($"projection `{projection.Name}`",
                        projection.VerifyBlocks.Select(b => (b.Name, b.Location)));
                    break;
            }
        }
    }

    private static void Report(
        string owner, IEnumerable<(string Name, SourceLocation Location)> blocks, List<Diagnostic> diagnostics)
    {
        var ordered = blocks
            .OrderBy(b => b.Location.Line).ThenBy(b => b.Location.Column)
            .ToList();
        var counts = ordered.GroupBy(b => b.Name, System.StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), System.StringComparer.Ordinal);
        foreach (var (name, location) in ordered)
        {
            if (counts[name] < 2)
                continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DuplicateVerifyLabel,
                $"verify label '{name}' is declared more than once on {owner}; the verify labels of one "
                + "declaration, with or without `forall`, must be unique because each names one "
                + "verification entry — rename one",
                DiagnosticSeverity.Error,
                location));
        }
    }
}
