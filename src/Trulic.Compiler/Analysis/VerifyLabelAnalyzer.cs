using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A function's <c>verify</c> labels, with or without <c>forall</c>, are one
/// namespace (<see cref="DiagnosticCodes.DuplicateVerifyLabel"/>, #922). A
/// label names the block's verification entry, so two blocks with one label
/// would reach every consumer of entry names — reports, the proof-status
/// sidecar, the editor's state store, <c>compile mutate</c> — as one claim.
/// Every colliding block is reported, as <see cref="CheckLabelAnalyzer"/> does
/// for check labels.
/// </summary>
public static class VerifyLabelAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var blocks = fn.VerifyBlocks.Select(b => (b.Name, b.Location))
                .Concat(fn.ForallBlocks.Select(b => (b.Name, b.Location)))
                .OrderBy(b => b.Location.Line).ThenBy(b => b.Location.Column)
                .ToList();
            var counts = blocks.GroupBy(b => b.Name, System.StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), System.StringComparer.Ordinal);
            foreach (var (name, location) in blocks)
            {
                if (counts[name] < 2)
                    continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateVerifyLabel,
                    $"verify label '{name}' is declared more than once on function `{fn.Name}`; a function's "
                    + "verify labels, with or without `forall`, must be unique because each names one "
                    + "verification entry — rename one",
                    DiagnosticSeverity.Error,
                    location));
            }
        }

        return diagnostics;
    }
}
